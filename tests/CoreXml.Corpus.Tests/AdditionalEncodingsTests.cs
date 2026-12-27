using System.IO.Pipelines;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class AdditionalEncodingsTests
{
    public sealed class GreetingDoc
    {
        public string? Text { get; set; }
    }

    private sealed class AliasEncodingProvider(string aliasName, Encoding target) : EncodingProvider
    {
        public override Encoding? GetEncoding(int codepage) => null;
        public override Encoding? GetEncoding(string name) =>
            string.Equals(name, aliasName, StringComparison.OrdinalIgnoreCase) ? target : null;
    }

    [Test]
    public void DetectEncoding_RecognizesUtf32WithAndWithoutBom()
    {
        XmlEncoding.DetectEncoding([0xFF, 0xFE, 0x00, 0x00]).ShouldBe(XmlDetectedEncoding.Utf32LittleEndianWithBom);
        XmlEncoding.DetectEncoding([0x00, 0x00, 0xFE, 0xFF]).ShouldBe(XmlDetectedEncoding.Utf32BigEndianWithBom);
        XmlEncoding.DetectEncoding([0x3C, 0x00, 0x00, 0x00]).ShouldBe(XmlDetectedEncoding.Utf32LittleEndian);
        XmlEncoding.DetectEncoding([0x00, 0x00, 0x00, 0x3C]).ShouldBe(XmlDetectedEncoding.Utf32BigEndian);
        XmlEncoding.IsUtf32(XmlDetectedEncoding.Utf32LittleEndian).ShouldBeTrue();
        XmlEncoding.IsUtf32(XmlDetectedEncoding.Utf32BigEndian).ShouldBeTrue();
        XmlEncoding.IsUtf32(XmlDetectedEncoding.Utf16LittleEndian).ShouldBeFalse();
    }

    [Test]
    public void ResolveXmlEncoding_ResolvesBuiltInsAndExplicitProviderWithStrictFallback()
    {
        Encoding? shiftJis = XmlEncoding.ResolveXmlEncoding("Shift_JIS", CodePagesEncodingProvider.Instance);
        shiftJis.ShouldNotBeNull();
        shiftJis.DecoderFallback.ShouldBeOfType<DecoderExceptionFallback>();
        shiftJis.EncoderFallback.ShouldBeOfType<EncoderExceptionFallback>();

        Encoding? iso88592 = XmlEncoding.ResolveXmlEncoding("ISO-8859-2", CodePagesEncodingProvider.Instance);
        iso88592.ShouldNotBeNull();
        iso88592.CodePage.ShouldBe(28592);

        var customProvider = new AliasEncodingProvider("x-stx-latin1", Encoding.Latin1);
        Encoding? custom = XmlEncoding.ResolveXmlEncoding("x-stx-latin1", customProvider);
        custom.ShouldNotBeNull();
        custom.CodePage.ShouldBe(28591);

        XmlEncoding.ResolveXmlEncoding("not a valid name!").ShouldBeNull();
        XmlEncoding.ResolveXmlEncoding("nonexistent-encoding-xyz", customProvider).ShouldBeNull();

        Encoding? latin1 = XmlEncoding.ResolveXmlEncoding("ISO-8859-1");
        latin1.ShouldNotBeNull();
        latin1.DecoderFallback.ShouldBeOfType<DecoderExceptionFallback>();
        latin1.EncoderFallback.ShouldBeOfType<EncoderExceptionFallback>();
        ShouldlyTestExtensions.ShouldThrowExact<EncoderFallbackException>(() => latin1.GetBytes("€"));
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            if (take <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public async Task ReviewRegressions_TruncatedMultibyteEof_AsyncUtf32MissingDecl_Utf8Aliases_AndEbcdic()
    {
        var opts = new XmlSerializerOptions
        {
            AllowAdditionalEncodings = true,
            EncodingProvider = CodePagesEncodingProvider.Instance,
        };

        // 1. Truncated Shift_JIS lead byte (0x82) at EOF after chunk boundary MUST throw XmlProcessingException!
        byte[] truncatedSjis = [.. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"Shift_JIS\"?><GreetingDoc><Text>"), 0x82];
        using (var chunked = new ChunkedReadStream(truncatedSjis, maxChunk: 7))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(chunked, opts));
        }
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream(truncatedSjis);
            _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts);
        });

        // 2. Async UTF-32 without XML declaration (both BOM and BOM-less) MUST be rejected!
        var utf32LeBom = new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true);
        byte[] utf32NoDeclWithBom = [.. utf32LeBom.GetPreamble(), .. utf32LeBom.GetBytes("<GreetingDoc><Text>hi</Text></GreetingDoc>")];
        byte[] utf32NoDeclNoBom = utf32LeBom.GetBytes("<GreetingDoc><Text>hi</Text></GreetingDoc>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(utf32NoDeclWithBom.AsSpan(), opts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream(utf32NoDeclWithBom);
            _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts);
        });
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream(utf32NoDeclNoBom);
            _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts);
        });

        // 3. Async UTF-8 aliases accepted when AllowAdditionalEncodings = true.
        byte[] utf8Alias = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"unicode-1-1-utf-8\"?><GreetingDoc><Text>alias-ok</Text></GreetingDoc>");
        using (var ms = new MemoryStream(utf8Alias))
        {
            ((await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts))?.Text).ShouldBe("alias-ok");
        }

        // 4. EBCDIC IBM037 valid round-trip + invalid PI rejection (sync & async).
        Encoding? ibm037 = XmlEncoding.ResolveXmlEncoding("IBM037", CodePagesEncodingProvider.Instance);
        if (ibm037 is not null)
        {
            byte[] ebcdicValid = ibm037.GetBytes("<?xml version=\"1.0\" encoding=\"IBM037\"?><GreetingDoc><Text>EBCDIC</Text></GreetingDoc>");
            (XmlSerializer.Deserialize<GreetingDoc>(ebcdicValid.AsSpan(), opts)?.Text).ShouldBe("EBCDIC");
            using (var ms = new MemoryStream(ebcdicValid))
            {
                ((await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts))?.Text).ShouldBe("EBCDIC");
            }

            byte[] ebcdicBadPi = ibm037.GetBytes("<?xmfoo encoding=\"IBM037\"?><GreetingDoc/>");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(ebcdicBadPi.AsSpan(), opts));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                using var ms = new MemoryStream(ebcdicBadPi);
                _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, opts);
            });
        }
    }
    [TestCase(false,true,"UTF-32")]
    [TestCase(true,true,"UTF-32")]
    [TestCase(false,false,"UTF-32LE")]
    [TestCase(true,false,"UTF-32BE")]
    public async Task Utf32_SyncAndAsync_RoundTripsWhenOptedIn_RejectedByDefault(bool bigEndian, bool withBom, string declName)
    {
        string xml = $"<?xml version=\"1.0\" encoding=\"{declName}\"?><GreetingDoc><Text>Hello Ω🙂</Text></GreetingDoc>";
        var enc = new UTF32Encoding(bigEndian, byteOrderMark: withBom, throwOnInvalidCharacters: true);
        byte[] preamble = withBom ? enc.GetPreamble() : [];
        byte[] payload = enc.GetBytes(xml);
        byte[] bytes = [.. preamble, .. payload];

        // Default strict UTF-8/UTF-16 profile MUST reject UTF-32.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(bytes.AsSpan()));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream(bytes);
            _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms);
        });

        var options = new XmlSerializerOptions { AllowAdditionalEncodings = true };

        // Sync span & stream & CreateReader
        GreetingDoc? fromSpan = XmlSerializer.Deserialize<GreetingDoc>(bytes.AsSpan(), options);
        (fromSpan?.Text).ShouldBe("Hello Ω🙂");

        using (var ms = new MemoryStream(bytes))
        {
            GreetingDoc? fromStream = XmlSerializer.Deserialize<GreetingDoc>(ms, options);
            (fromStream?.Text).ShouldBe("Hello Ω🙂");
        }

        // Async Stream & PipeReader
        using (var ms = new MemoryStream(bytes))
        {
            GreetingDoc? fromAsync = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, options);
            (fromAsync?.Text).ShouldBe("Hello Ω🙂");
        }

        using (var ms = new MemoryStream(bytes))
        {
            PipeReader pipe = PipeReader.Create(ms);
            GreetingDoc? fromPipe = await XmlSerializer.DeserializeAsync<GreetingDoc>(pipe, options);
            (fromPipe?.Text).ShouldBe("Hello Ω🙂");
        }
    }
    [TestCase("Shift_JIS","こんにちは世界")]
    [TestCase("EUC-JP","日本語テスト")]
    [TestCase("ISO-2022-JP","漢字とカナ")]
    [TestCase("ISO-8859-2","Zażółć gęślą jaźń")]
    [TestCase("US-ASCII","Plain ASCII 123")]
    public async Task RegionalEncodings_ViaExplicitEncodingProvider_SyncAndAsync(string encodingName, string expectedText)
    {
        Encoding? codec = XmlEncoding.ResolveXmlEncoding(encodingName, CodePagesEncodingProvider.Instance);
        codec.ShouldNotBeNull();
        string xml = $"<?xml version=\"1.0\" encoding=\"{encodingName}\"?><GreetingDoc><Text>{expectedText}</Text></GreetingDoc>";
        byte[] bytes = codec.GetBytes(xml);

        // Default options MUST reject regional/non-UTF-8 declarations.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(bytes.AsSpan()));

        var options = new XmlSerializerOptions
        {
            AllowAdditionalEncodings = true,
            EncodingProvider = CodePagesEncodingProvider.Instance,
        };

        // Sync span
        GreetingDoc? syncResult = XmlSerializer.Deserialize<GreetingDoc>(bytes.AsSpan(), options);
        (syncResult?.Text).ShouldBe(expectedText);

        // Sync CreateReader(Stream)
        using (var ms = new MemoryStream(bytes))
        using (CoreXmlReader reader = options.CreateReader(ms))
        {
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.LocalName.ShouldBe("GreetingDoc");
            reader.Read().ShouldBeTrue();
            reader.LocalName.ShouldBe("Text");
            reader.ReadElementContentAsString().ShouldBe(expectedText);
        }

        // Async Stream
        using (var ms = new MemoryStream(bytes))
        {
            GreetingDoc? asyncResult = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, options);
            (asyncResult?.Text).ShouldBe(expectedText);
        }
    }

    [Test]
    public async Task CustomEncodingProvider_And_InvalidByteSequence_StrictRejection()
    {
        var customProvider = new AliasEncodingProvider("x-custom-cp1252", XmlEncoding.Windows1252);
        var options = new XmlSerializerOptions { EncodingProvider = customProvider };

        byte[] validBytes = XmlEncoding.Windows1252.GetBytes(
            "<?xml version=\"1.0\" encoding=\"x-custom-cp1252\"?><GreetingDoc><Text>€100</Text></GreetingDoc>");
        (XmlSerializer.Deserialize<GreetingDoc>(validBytes.AsSpan(), options)?.Text).ShouldBe("€100");

        using (var ms = new MemoryStream(validBytes))
        {
            ((await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, options))?.Text).ShouldBe("€100");
        }

        // Undefined byte sequence in custom Shift_JIS alias MUST fail closed with DecoderFallback.ExceptionFallback!
        Encoding sjis = XmlEncoding.ResolveXmlEncoding("Shift_JIS", CodePagesEncodingProvider.Instance)!;
        var customSjisProvider = new AliasEncodingProvider("x-custom-sjis", sjis);
        var sjisCustomOpts = new XmlSerializerOptions { EncodingProvider = customSjisProvider };
        byte[] invalidBytes = [.. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"x-custom-sjis\"?><GreetingDoc><Text>"), 0x82, 0x00, .. Encoding.ASCII.GetBytes("</Text></GreetingDoc>")];
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(invalidBytes.AsSpan(), sjisCustomOpts));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream(invalidBytes);
            _ = await XmlSerializer.DeserializeAsync<GreetingDoc>(ms, sjisCustomOpts);
        });

        // BOM / declaration conflict MUST fail closed even with AllowAdditionalEncodings = true.
        byte[] conflictingBom = [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"Shift_JIS\"?><GreetingDoc/>")];
        var sjisOpts = new XmlSerializerOptions { AllowAdditionalEncodings = true, EncodingProvider = CodePagesEncodingProvider.Instance };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<GreetingDoc>(conflictingBom.AsSpan(), sjisOpts));
    }

    [Test]
    public void W3cCorpus_JapaneseEncodings_ParseSuccessfullyWithEncodingProvider()
    {
        string? corpusRoot = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT");
        if (string.IsNullOrEmpty(corpusRoot))
        {
            string candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "corpus", "w3c-20130923", "xmlconf"));
            if (Directory.Exists(candidate))
                corpusRoot = candidate;
        }
        if (string.IsNullOrEmpty(corpusRoot) || !Directory.Exists(corpusRoot))
            return;

        string japaneseDir = Path.Combine(corpusRoot, "japanese");
        if (!Directory.Exists(japaneseDir))
            return;

        var options = new XmlSerializerOptions
        {
            AllowDtd = true,
            AllowAdditionalEncodings = true,
            EncodingProvider = CodePagesEncodingProvider.Instance,
        };

        string[] validJapaneseFiles =
        [
            "pr-xml-euc-jp.xml",
            "pr-xml-iso-2022-jp.xml",
            "pr-xml-shift_jis.xml",
            "weekly-euc-jp.xml",
            "weekly-iso-2022-jp.xml",
            "weekly-shift_jis.xml",
        ];

        int verifiedCount = 0;
        var defaultOpts = new XmlSerializerOptions { AllowDtd = true };
        foreach (string fileName in validJapaneseFiles)
        {
            string fullPath = Path.Combine(japaneseDir, fileName);
            if (!File.Exists(fullPath)) continue;

            // Without AllowAdditionalEncodings, line 1 fails on UnsupportedEncoding.
            using (FileStream fsDefault = File.OpenRead(fullPath))
            {
                XmlProcessingException defaultEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                {
                    using CoreXmlReader r = defaultOpts.CreateReader(fsDefault);
                    while (r.Read()) { }
                });
                var defaultCause = defaultEx.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                defaultCause.Code.ShouldBe(CoreXml.Internal.Reader.ParserErrorCode.UnsupportedEncoding);
            }

            // With AllowAdditionalEncodings + CodePagesEncodingProvider, the Japanese declaration and Japanese
            // DOCTYPE name decode cleanly and stop ONLY at the external SYSTEM DTD (ExternalResourceProhibited).
            using (FileStream fs = File.OpenRead(fullPath))
            {
                XmlProcessingException optInEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                {
                    using CoreXmlReader reader = options.CreateReader(fs);
                    while (reader.Read()) { }
                });
                var optInCause = optInEx.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                optInCause.Code.ShouldBe(CoreXml.Internal.Reader.ParserErrorCode.ExternalResource);
            }
            verifiedCount++;
        }

        (verifiedCount >= 4).ShouldBeTrue("Expected authentic W3C Japanese corpus fixtures to be verified.");
    }
}
