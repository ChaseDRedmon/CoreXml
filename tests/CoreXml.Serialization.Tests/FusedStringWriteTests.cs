using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(64)]
    [TestCase(257)]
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

            Encoding.UTF8.GetString(sbText.WrittenSpan).ShouldBe(value);
            Encoding.UTF8.GetString(sbAttr.WrittenSpan).ShouldBe(value);
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }
    [TestCase("a&b","a&amp;b","a&amp;b")]
    [TestCase("a<b","a&lt;b","a&lt;b")]
    [TestCase("a>b","a&gt;b","a&gt;b")]
    [TestCase("a\rb","a&#xD;b","a&#xD;b")]
    [TestCase("a\"b","a\"b","a&quot;b")]
    [TestCase("a\nb","a\nb","a&#xA;b")]
    [TestCase("a\tb","a\tb","a&#x9;b")]
    [TestCase("héllo😀world","héllo😀world","héllo😀world")]
    [TestCase("0123456789abcdef&tail","0123456789abcdef&amp;tail","0123456789abcdef&amp;tail")]
    [TestCase("0123456789abcdef\"tail","0123456789abcdef\"tail","0123456789abcdef&quot;tail")]
    [TestCase("0123456789abcdef\u00E9tail","0123456789abcdef\u00E9tail","0123456789abcdef\u00E9tail")]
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

            Encoding.UTF8.GetString(sbText.WrittenSpan).ShouldBe(expectedText);
            Encoding.UTF8.GetString(sbAttr.WrittenSpan).ShouldBe(expectedAttr);
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }
    [TestCase("\0")]
    [TestCase("short\0end")]
    [TestCase("short&bad\0end")]
    [TestCase("0123456789abcdef\0tail")]
    [TestCase("0123456789abcdef&bad\0tail")]
    [TestCase("\00123456789abcdef_long")]
    [TestCase("short\u0008end")]
    [TestCase("short\u000Bend")]
    [TestCase("short\u000Cend")]
    [TestCase("0123456789abcdef\u001Ftail")]
    [TestCase("0123456789abcdef\uFFFEtail")]
    [TestCase("0123456789abcdef\uFFFFtail")]
    public void WriteValidatedTextAndAttribute_InvalidXmlChars_ThrowWithoutAdvancingBuffer(string invalid)
    {
        AssertInvalidThrowsWithoutAdvancingBuffer(invalid);
    }

    [Test]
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

    [Test]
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

            ArgumentException? expectedEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(invalid));

            ArgumentException? textEx = null;
            try { FastXmlEscape.WriteValidatedText(ref sbText, invalid); }
            catch (ArgumentException ex) { textEx = ex; }
            textEx.ShouldNotBeNull();
            textEx!.Message.ShouldBe(expectedEx.Message);
            textEx.ParamName.ShouldBe(expectedEx.ParamName);
            sbText.Length.ShouldBe(beforeText);
            Encoding.UTF8.GetString(sbText.WrittenSpan).ShouldBe("hdr:");

            ArgumentException? attrEx = null;
            try { FastXmlEscape.WriteValidatedAttribute(ref sbAttr, invalid); }
            catch (ArgumentException ex) { attrEx = ex; }
            attrEx.ShouldNotBeNull();
            attrEx!.Message.ShouldBe(expectedEx.Message);
            attrEx.ParamName.ShouldBe(expectedEx.ParamName);
            sbAttr.Length.ShouldBe(beforeAttr);
            Encoding.UTF8.GetString(sbAttr.WrittenSpan).ShouldBe("hdr:");
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }

    private static void AssertInvalidThrowsWithoutAdvancingBuffer(string invalid)
    {
        ArgumentException expectedEx = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(invalid));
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
                NUnit.Framework.Assert.Fail("Expected ArgumentException for invalid text.");
            }
            catch (ArgumentException ex)
            {
                ex.Message.ShouldBe(expectedEx.Message);
                ex.ParamName.ShouldBe(expectedEx.ParamName);
                sbText.Length.ShouldBe(beforeText);
                Encoding.UTF8.GetString(sbText.WrittenSpan).ShouldBe("prefix:");
            }

            try
            {
                FastXmlEscape.WriteValidatedAttribute(ref sbAttr, invalid);
                NUnit.Framework.Assert.Fail("Expected ArgumentException for invalid attribute.");
            }
            catch (ArgumentException ex)
            {
                ex.Message.ShouldBe(expectedEx.Message);
                ex.ParamName.ShouldBe(expectedEx.ParamName);
                sbAttr.Length.ShouldBe(beforeAttr);
                Encoding.UTF8.GetString(sbAttr.WrittenSpan).ShouldBe("prefix:");
            }
        }
        finally
        {
            sbText.Dispose();
            sbAttr.Dispose();
        }
    }
    [TestCase("x")]
    [TestCase("0123456789abcdef")]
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
                    textEx.ShouldNotBeNull();
                    textEx!.Message.ShouldBe(expectedEx.Message);
                    textEx.ParamName.ShouldBe(expectedEx.ParamName);
                    sbFusedText.Length.ShouldBe(0);

                    ArgumentException? attrEx = null;
                    try { FastXmlEscape.WriteValidatedAttribute(ref sbFusedAttr, s); }
                    catch (ArgumentException ex) { attrEx = ex; }
                    attrEx.ShouldNotBeNull();
                    attrEx!.Message.ShouldBe(expectedEx.Message);
                    attrEx.ParamName.ShouldBe(expectedEx.ParamName);
                    sbFusedAttr.Length.ShouldBe(0);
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
                        sbRefText.WrittenSpan.SequenceEqual(sbFusedText.WrittenSpan).ShouldBeTrue($"Text mismatch at U+{u:X4}");
                        sbRefAttr.WrittenSpan.SequenceEqual(sbFusedAttr.WrittenSpan).ShouldBeTrue($"Attr mismatch at U+{u:X4}");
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

    [Test]
    public void WriteValidated_NullThrowsArgumentNullException()
    {
        Span<byte> init = stackalloc byte[16];
        var sb = new FastUtf8Buffer(init);
        try
        {
            try
            {
                FastXmlEscape.WriteValidatedText(ref sb, null!);
                NUnit.Framework.Assert.Fail("Expected ArgumentNullException.");
            }
            catch (ArgumentNullException)
            {
            }

            try
            {
                FastXmlEscape.WriteValidatedAttribute(ref sb, null!);
                NUnit.Framework.Assert.Fail("Expected ArgumentNullException.");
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

    [Test]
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
            fast.ShouldBe(expected);
            FusedStringModel round = XmlSerializer.Deserialize<FusedStringModel>(fast.AsSpan())!;
            round.Tag.ShouldBe(model.Tag);
            round.Value.ShouldBe(model.Value);
            round.Items.ShouldBe(model.Items);
        }

        var invalidModel = new FusedStringModel { Tag = "ok", Value = "bad\0val" };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(invalidModel));
    }

    [Test]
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
        read.Buffer.ToArray().ShouldBe(expected);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();

        var invalidModel = new FusedStringModel { Tag = "ok", Value = "bad\0stream" };
        var errPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => XmlSerializer.SerializeAsync(errPipe.Writer, invalidModel, streamOpts));
        await errPipe.Writer.CompleteAsync();
        await errPipe.Reader.CompleteAsync();
    }
}
