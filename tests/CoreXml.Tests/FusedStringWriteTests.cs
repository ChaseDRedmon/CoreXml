using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed class FusedStringWriteTests
{
    public sealed class FusedStringModel
    {
        [XmlAttribute("tag")]
        public string? Tag { get; set; }

        public string? Value { get; set; }

        public List<string?>? Items { get; set; }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(257)]
    public void WriteValidatedTextAndAttribute_PlainAsciiAllLengths_MatchOracle(int length)
    {
        string value = new string('A', length);
        Span<byte> initText = stackalloc byte[64];
        Span<byte> initAttr = stackalloc byte[64];
        var sbText = new FastUtf8Buffer(initText);
        var sbAttr = new FastUtf8Buffer(initAttr);
        try
        {
            FastXmlEscape.WriteValidatedText(ref sbText, value);
            FastXmlEscape.WriteValidatedAttribute(ref sbAttr, value);

            Assert.Equal(value, Encoding.UTF8.GetString(sbText.WrittenSpan));
            Assert.Equal(value, Encoding.UTF8.GetString(sbAttr.WrittenSpan));
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }

    [Theory]
    [InlineData("a&b", "a&amp;b", "a&amp;b")]
    [InlineData("a<b", "a&lt;b", "a&lt;b")]
    [InlineData("a>b", "a&gt;b", "a&gt;b")]
    [InlineData("a\rb", "a&#xD;b", "a&#xD;b")]
    [InlineData("a\"b", "a\"b", "a&quot;b")]
    [InlineData("a\nb", "a\nb", "a&#xA;b")]
    [InlineData("a\tb", "a\tb", "a&#x9;b")]
    [InlineData("héllo😀world", "héllo😀world", "héllo😀world")]
    [InlineData("0123456789abcdef&tail", "0123456789abcdef&amp;tail", "0123456789abcdef&amp;tail")]
    [InlineData("0123456789abcdef\"tail", "0123456789abcdef\"tail", "0123456789abcdef&quot;tail")]
    [InlineData("0123456789abcdef\u00E9tail", "0123456789abcdef\u00E9tail", "0123456789abcdef\u00E9tail")]
    public void WriteValidatedTextAndAttribute_EscapesAndUnicode_MatchExpectedUtf8(
        string input, string expectedText, string expectedAttr)
    {
        Span<byte> initText = stackalloc byte[64];
        Span<byte> initAttr = stackalloc byte[64];
        var sbText = new FastUtf8Buffer(initText);
        var sbAttr = new FastUtf8Buffer(initAttr);
        try
        {
            FastXmlEscape.WriteValidatedText(ref sbText, input);
            FastXmlEscape.WriteValidatedAttribute(ref sbAttr, input);

            Assert.Equal(expectedText, Encoding.UTF8.GetString(sbText.WrittenSpan));
            Assert.Equal(expectedAttr, Encoding.UTF8.GetString(sbAttr.WrittenSpan));
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }

    [Theory]
    [InlineData("\0")]
    [InlineData("short\0end")]
    [InlineData("short&bad\0end")]
    [InlineData("0123456789abcdef\0tail")]
    [InlineData("0123456789abcdef&bad\0tail")]
    [InlineData("\00123456789abcdef_long")]
    [InlineData("short\u0008end")]
    [InlineData("short\u000Bend")]
    [InlineData("short\u000Cend")]
    [InlineData("0123456789abcdef\u001Ftail")]
    [InlineData("0123456789abcdef\uFFFEtail")]
    [InlineData("0123456789abcdef\uFFFFtail")]
    public void WriteValidatedTextAndAttribute_InvalidXmlChars_ThrowWithoutAdvancingBuffer(string invalid)
    {
        AssertInvalidThrowsWithoutAdvancingBuffer(invalid);
    }

    [Fact]
    public void WriteValidatedTextAndAttribute_LoneSurrogates_ThrowWithoutAdvancingBuffer()
    {
        // Construct lone surrogates at runtime so xUnit serialization does not normalize them to U+FFFD.
        string[] cases =
        [
            "short" + '\uD800' + "end",
            "short" + '\uDC00' + "end",
            "0123456789abcdef" + '\uD800' + "tail",
            "0123456789abcdef" + '\uDC00' + "tail",
            '\uD800' + "0123456789abcdef_long",
        ];

        foreach (string invalid in cases)
            AssertInvalidThrowsWithoutAdvancingBuffer(invalid);
    }

    [Fact]
    public void WriteValidatedTextAndAttribute_InvalidAfterBufferGrowth_PreservesPriorContentAndLength()
    {
        string invalid = new string('A', 40) + "\0tail";
        Span<byte> tinyText = stackalloc byte[8];
        Span<byte> tinyAttr = stackalloc byte[8];
        var sbText = new FastUtf8Buffer(tinyText);
        var sbAttr = new FastUtf8Buffer(tinyAttr);
        try
        {
            sbText.Write("hdr:"u8);
            sbAttr.Write("hdr:"u8);
            int beforeText = sbText.Length;
            int beforeAttr = sbAttr.Length;

            ArgumentException? expectedEx = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(invalid));

            ArgumentException? textEx = null;
            try { FastXmlEscape.WriteValidatedText(ref sbText, invalid); }
            catch (ArgumentException ex) { textEx = ex; }
            Assert.NotNull(textEx);
            Assert.Equal(expectedEx.Message, textEx!.Message);
            Assert.Equal(expectedEx.ParamName, textEx.ParamName);
            Assert.Equal(beforeText, sbText.Length);
            Assert.Equal("hdr:", Encoding.UTF8.GetString(sbText.WrittenSpan));

            ArgumentException? attrEx = null;
            try { FastXmlEscape.WriteValidatedAttribute(ref sbAttr, invalid); }
            catch (ArgumentException ex) { attrEx = ex; }
            Assert.NotNull(attrEx);
            Assert.Equal(expectedEx.Message, attrEx!.Message);
            Assert.Equal(expectedEx.ParamName, attrEx.ParamName);
            Assert.Equal(beforeAttr, sbAttr.Length);
            Assert.Equal("hdr:", Encoding.UTF8.GetString(sbAttr.WrittenSpan));
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }

    private static void AssertInvalidThrowsWithoutAdvancingBuffer(string invalid)
    {
        ArgumentException expectedEx = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(invalid));
        Span<byte> initText = stackalloc byte[64];
        Span<byte> initAttr = stackalloc byte[64];
        var sbText = new FastUtf8Buffer(initText);
        var sbAttr = new FastUtf8Buffer(initAttr);
        try
        {
            sbText.Write("prefix:"u8);
            sbAttr.Write("prefix:"u8);
            int beforeText = sbText.Length;
            int beforeAttr = sbAttr.Length;

            try
            {
                FastXmlEscape.WriteValidatedText(ref sbText, invalid);
                Assert.Fail("Expected ArgumentException for invalid text.");
            }
            catch (ArgumentException ex)
            {
                Assert.Equal(expectedEx.Message, ex.Message);
                Assert.Equal(expectedEx.ParamName, ex.ParamName);
                Assert.Equal(beforeText, sbText.Length);
                Assert.Equal("prefix:", Encoding.UTF8.GetString(sbText.WrittenSpan));
            }

            try
            {
                FastXmlEscape.WriteValidatedAttribute(ref sbAttr, invalid);
                Assert.Fail("Expected ArgumentException for invalid attribute.");
            }
            catch (ArgumentException ex)
            {
                Assert.Equal(expectedEx.Message, ex.Message);
                Assert.Equal(expectedEx.ParamName, ex.ParamName);
                Assert.Equal(beforeAttr, sbAttr.Length);
                Assert.Equal("prefix:", Encoding.UTF8.GetString(sbAttr.WrittenSpan));
            }
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }

    [Theory]
    [InlineData("x")]
    [InlineData("0123456789abcdef")]
    public void WriteValidated_EveryCodeUnit_MatchesOracleValidationAndEscaping(string prefix)
    {
        Span<byte> initText = stackalloc byte[64];
        Span<byte> initAttr = stackalloc byte[64];
        Span<byte> initRefText = stackalloc byte[64];
        Span<byte> initRefAttr = stackalloc byte[64];
        for (int u = 0; u <= 0xFFFF; u++)
        {
            string s = prefix + (char)u + "y";
            ArgumentException? expectedEx = null;
            try
            {
                FastWriteValidation.Validate(s);
            }
            catch (ArgumentException ex)
            {
                expectedEx = ex;
            }

            var sbFusedText = new FastUtf8Buffer(initText);
            var sbFusedAttr = new FastUtf8Buffer(initAttr);
            try
            {
                if (expectedEx is not null)
                {
                    ArgumentException? textEx = null;
                    try { FastXmlEscape.WriteValidatedText(ref sbFusedText, s); }
                    catch (ArgumentException ex) { textEx = ex; }
                    Assert.NotNull(textEx);
                    Assert.Equal(expectedEx.Message, textEx!.Message);
                    Assert.Equal(expectedEx.ParamName, textEx.ParamName);
                    Assert.Equal(0, sbFusedText.Length);

                    ArgumentException? attrEx = null;
                    try { FastXmlEscape.WriteValidatedAttribute(ref sbFusedAttr, s); }
                    catch (ArgumentException ex) { attrEx = ex; }
                    Assert.NotNull(attrEx);
                    Assert.Equal(expectedEx.Message, attrEx!.Message);
                    Assert.Equal(expectedEx.ParamName, attrEx.ParamName);
                    Assert.Equal(0, sbFusedAttr.Length);
                }
                else
                {
                    FastXmlEscape.WriteValidatedText(ref sbFusedText, s);
                    FastXmlEscape.WriteValidatedAttribute(ref sbFusedAttr, s);

                    var sbRefText = new FastUtf8Buffer(initRefText);
                    var sbRefAttr = new FastUtf8Buffer(initRefAttr);
                    try
                    {
                        FastXmlEscape.WriteText(ref sbRefText, s);
                        FastXmlEscape.WriteAttribute(ref sbRefAttr, s);
                        Assert.True(sbRefText.WrittenSpan.SequenceEqual(sbFusedText.WrittenSpan), $"Text mismatch at U+{u:X4}");
                        Assert.True(sbRefAttr.WrittenSpan.SequenceEqual(sbFusedAttr.WrittenSpan), $"Attr mismatch at U+{u:X4}");
                    }
                    finally
                    {
                        sbRefText.Dispose();
                        sbRefAttr.Dispose();
                    }
                }
            }
            finally
            {
                sbFusedText.Dispose();
                sbFusedAttr.Dispose();
            }
        }
    }

    [Fact]
    public void WriteValidated_NullThrowsArgumentNullException()
    {
        Span<byte> init = stackalloc byte[16];
        var sb = new FastUtf8Buffer(init);
        try
        {
            try
            {
                FastXmlEscape.WriteValidatedText(ref sb, null!);
                Assert.Fail("Expected ArgumentNullException.");
            }
            catch (ArgumentNullException)
            {
            }

            try
            {
                FastXmlEscape.WriteValidatedAttribute(ref sb, null!);
                Assert.Fail("Expected ArgumentNullException.");
            }
            catch (ArgumentNullException)
            {
            }
        }
        finally
        {
            sb.Dispose();
        }
    }

    [Fact]
    public void ReflectionFastWrite_ShortAndLongStrings_RoundTripAndRejectInvalidCharsAcrossCompiledCalls()
    {
        var model = new FusedStringModel
        {
            Tag = "k1",
            Value = "Widget-01",
            Items = ["a", "Item-001", "0123456789abcdef_plain", "Tom & Jerry <3> \"ok\"\r\n😀"]
        };

        var generalOpts = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, generalOpts);

        for (int i = 0; i < 4; i++)
        {
            byte[] fast = XmlSerializer.SerializeToUtf8Bytes(model);
            Assert.Equal(expected, fast);
            FusedStringModel round = XmlSerializer.Deserialize<FusedStringModel>(fast.AsSpan())!;
            Assert.Equal(model.Tag, round.Tag);
            Assert.Equal(model.Value, round.Value);
            Assert.Equal(model.Items, round.Items);
        }

        var invalidModel = new FusedStringModel { Tag = "ok", Value = "bad\0val" };
        Assert.Throws<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(invalidModel));
    }

    [Fact]
    public async Task ReflectionFastWriteStreaming_ShortAndLongStrings_RoundTripAndRejectInvalidChars()
    {
        var model = new FusedStringModel
        {
            Tag = "stream-tag",
            Value = "short",
            Items = Enumerable.Range(0, 64).Select(i => (string?)(i % 2 == 0 ? $"s{i}" : $"0123456789abcdef_item_{i}")).ToList()
        };
        var streamOpts = new XmlSerializerOptions { DefaultBufferSize = 256 };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, new XmlSerializerOptions { IgnoreReferenceCycles = true });

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await XmlSerializer.SerializeAsync(pipe.Writer, model, streamOpts);
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        Assert.Equal(expected, read.Buffer.ToArray());
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();

        var invalidModel = new FusedStringModel { Tag = "ok", Value = "bad\0stream" };
        var errPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await Assert.ThrowsAsync<ArgumentException>(() => XmlSerializer.SerializeAsync(errPipe.Writer, invalidModel, streamOpts));
        await errPipe.Writer.CompleteAsync();
        await errPipe.Reader.CompleteAsync();
    }
}
