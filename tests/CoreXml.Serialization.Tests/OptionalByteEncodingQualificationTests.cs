using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OptionalByteEncodingQualificationTests
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16Le = new UnicodeEncoding(false, false, true);
    private static readonly Encoding StrictUtf16Be = new UnicodeEncoding(true, false, true);
    private static readonly Encoding StrictLatin1 = CreateStrictLatin1();
    private static readonly Encoding StrictWindows1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    private static Encoding CreateStrictLatin1()
    {
        var enc = (Encoding)Encoding.Latin1.Clone();
        enc.EncoderFallback = EncoderFallback.ExceptionFallback;
        enc.DecoderFallback = DecoderFallback.ExceptionFallback;
        return enc;
    }

    public static IEnumerable<object[]> AdmittedCaseInsensitiveNames()
    {
        string[] latinNames = ["iso-8859-1", "ISO-8859-1", "Iso-8859-1", "latin1", "LATIN1", "LaTiN1"];
        string[] winNames = ["windows-1252", "WINDOWS-1252", "Windows-1252", "wInDoWs-1252", "cp1252", "CP1252", "Cp1252"];
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        {
            foreach (string name in latinNames) yield return [edition, name, false];
            foreach (string name in winNames) yield return [edition, name, true];
        }
    }

    public sealed class EncodedBook
    {
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public int Year { get; set; }
    }
    [TestCaseSource(nameof(AdmittedCaseInsensitiveNames))]
    public async Task Public_routes_accept_case_insensitive_declarations_and_preserve_stream_ownership(
        Xml10Edition edition, string declarationName, bool windows)
    {
        byte[] textBytes = windows ? [0x93, 0x80, 0x94, 0x20, 0x97, 0x20, 0x85] : [0xE9, 0x20, 0xF1, 0x20, 0xFC];
        string expectedText = windows ? "\u201C\u20AC\u201D \u2014 \u2026" : "\u00E9 \u00F1 \u00FC";
        byte[] authorBytes = windows ? [0x8C, 0x61, 0x9C] : [0xC9, 0x6C, 0xE8];
        string expectedAuthor = windows ? "\u0152a\u0153" : "\u00C9l\u00E8";

        byte[] docBytes =
        [
            .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><EncodedBook><Title>"),
            .. textBytes,
            .. Encoding.ASCII.GetBytes("</Title><Author>"),
            .. authorBytes,
            .. Encoding.ASCII.GetBytes("</Author><Year>2026</Year></EncodedBook>")
        ];
        byte[] scalarBytes =
        [
            .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><String>"),
            .. textBytes,
            .. Encoding.ASCII.GetBytes("</String>")
        ];
        byte[] listBytes =
        [
            .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><List><Item>"),
            .. textBytes,
            .. Encoding.ASCII.GetBytes("</Item><Item>"),
            .. authorBytes,
            .. Encoding.ASCII.GetBytes("</Item></List>")
        ];

        var options = new XmlSerializerOptions { XmlEdition = edition, AllowLatin1AndWindows1252 = true };

        // 1. CreateReader(Stream) sync & async + CreateEventReader(Stream) sync & async
        foreach (bool events in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var input = new TrackingNonSeekableStream(docBytes, chunkSize: 3);
            using var reader = events ? options.CreateEventReader(input) : options.CreateReader(input);
            string? title = null, author = null;
            string currentElement = "";
            while (asynchronous ? await reader.ReadAsync() : reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element) currentElement = reader.Name;
                else if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    if (string.Equals(currentElement, "Title", StringComparison.Ordinal)) title = reader.Value;
                    else if (string.Equals(currentElement, "Author", StringComparison.Ordinal)) author = reader.Value;
                }
            }
            title.ShouldBe(expectedText);
            author.ShouldBe(expectedAuthor);
            reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Close();
            input.Disposals.ShouldBe(0);
            input.Seeks.ShouldBe(0);
            input.CanRead.ShouldBeTrue();
        }

        // 2. XmlSerializer.Deserialize<T>(Stream) and Deserialize(Stream, Type)
        using (var s1 = new TrackingNonSeekableStream(docBytes, chunkSize: 7))
        {
            var book = Serializer.Deserialize<EncodedBook>(s1, options)!;
            book.Title.ShouldBe(expectedText);
            book.Author.ShouldBe(expectedAuthor);
            book.Year.ShouldBe(2026);
            s1.Disposals.ShouldBe(0);
            s1.Seeks.ShouldBe(0);
            s1.CanRead.ShouldBeTrue();
        }
        using (var s2 = new TrackingNonSeekableStream(docBytes, chunkSize: 7))
        {
            var book = Serializer.Deserialize(s2, typeof(EncodedBook), options).ShouldBeOfType<EncodedBook>();
            book.Title.ShouldBe(expectedText);
            book.Author.ShouldBe(expectedAuthor);
            book.Year.ShouldBe(2026);
            s2.Disposals.ShouldBe(0);
            s2.CanRead.ShouldBeTrue();
        }

        // 3. XmlSerializer.DeserializeAsync<T>(Stream) and DeserializeAsyncEnumerable<T>(Stream)
        using (var s3 = new TrackingNonSeekableStream(scalarBytes, chunkSize: 1))
        {
            (await Serializer.DeserializeAsync<string>(s3, options)).ShouldBe(expectedText);
            s3.Disposals.ShouldBe(0);
            s3.CanRead.ShouldBeTrue();
        }
        using (var s4 = new TrackingNonSeekableStream(listBytes, chunkSize: 1))
        {
            var items = new List<string?>();
            await foreach (string? item in Serializer.DeserializeAsyncEnumerable<string>(s4, options))
                items.Add(item);
            items.ShouldBe([expectedText, expectedAuthor]);
            s4.Disposals.ShouldBe(0);
            s4.CanRead.ShouldBeTrue();
        }

        // 4. ValidateInternalDtd(Stream)
        byte[] dtdBytes =
        [
            .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><!DOCTYPE r [<!ELEMENT r (#PCDATA)>]><r>"),
            .. textBytes,
            .. Encoding.ASCII.GetBytes("</r>")
        ];
        using (var s5 = new TrackingNonSeekableStream(dtdBytes, chunkSize: 2))
        {
            var dtdOptions = new XmlSerializerOptions { XmlEdition = edition, AllowLatin1AndWindows1252 = true, AllowDtd = true };
            var verdict = dtdOptions.ValidateInternalDtd(s5);
            verdict.Validity.ShouldBe(XmlDtdValidity.Valid);
            verdict.ReachedEndOfFile.ShouldBeTrue();
            verdict.IsComplete.ShouldBeTrue();
            s5.Disposals.ShouldBe(0);
            s5.CanRead.ShouldBeTrue();
        }
    }

    public static IEnumerable<object[]> BomAndSignatureConflictCases()
    {
        string[] optionalDecls = ["iso-8859-1", "ISO-8859-1", "latin1", "LATIN1", "windows-1252", "WINDOWS-1252", "cp1252", "CP1252"];
        string[] unsupportedLatinAliases = ["iso_8859-1", "iso8859-1", "l1", "ibm819", "cp819", "csisolatin1", "iso-ir-100", "us-ascii", "ascii"];
        foreach (bool allow in new[] { false, true })
        {
            foreach (string decl in optionalDecls)
            {
                yield return ["utf-8-bom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16le-bom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16be-bom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16le-nobom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16be-nobom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-32le-bom", decl, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-32be-bom", decl, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-32le-nobom", decl, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-32be-nobom", decl, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
            }

            foreach (string decl in unsupportedLatinAliases)
            {
                yield return ["none", decl, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-8-bom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16le-bom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
                yield return ["utf-16be-nobom", decl, allow, nameof(ParserErrorCode.InvalidEncoding)];
            }

            foreach (string unknown in new[] { "utf8", "windows-1251", "shift_jis", new string('z', 80) })
            {
                yield return ["none", unknown, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-8-bom", unknown, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
                yield return ["utf-16le-bom", unknown, allow, nameof(ParserErrorCode.UnsupportedEncoding)];
            }
        }
    }
    [TestCaseSource(nameof(BomAndSignatureConflictCases))]
    public async Task Declaration_BOM_and_signature_conflicts_and_unsupported_aliases_fail_deterministically(
        string signatureKind, string declarationName, bool allowOptional, string expectedCodeName)
    {
        var expectedCode = Enum.Parse<ParserErrorCode>(expectedCodeName);
        byte[] bytes = EncodeDeclarationDocument(signatureKind, declarationName);
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = allowOptional };

        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new TrackingNonSeekableStream(bytes, chunkSize: 1);
            if (signatureKind.StartsWith("utf-32", StringComparison.Ordinal))
            {
                // UTF-32 signatures fail immediately during bounded initial prime in CreateReader(Stream).
                var primeErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => options.CreateReader(stream));
                primeErr.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(expectedCode);
                stream.Disposals.ShouldBe(0);
                stream.CanRead.ShouldBeTrue();
                continue;
            }

            using var reader = options.CreateReader(stream);
            var err = asynchronous
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { while (await reader.ReadAsync()) { } })
                : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });

            var failure = err.InnerException.ShouldBeOfType<ParserFailure>();
            failure.Code.ShouldBe(expectedCode);
            AssertDiagnosticStability(reader, stream, err);
        }

        // XmlSerializer.Deserialize(Stream) also rejects with the same ParserErrorCode.
        using var desStream = new TrackingNonSeekableStream(bytes, chunkSize: 3);
        var desErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(desStream, options));
        desErr.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(expectedCode);
        desStream.Disposals.ShouldBe(0);
        desStream.CanRead.ShouldBeTrue();
    }
    [TestCase("iso-8859-1")]
    [TestCase("LATIN1")]
    [TestCase("windows-1252")]
    [TestCase("CP1252")]
    public void Disabled_AllowLatin1AndWindows1252_rejects_no_BOM_declarations_as_UnsupportedEncoding(string declarationName)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><String>ok</String>");
        var options = new XmlSerializerOptions(); // default false
        options.AllowLatin1AndWindows1252.ShouldBeFalse();

        using var s1 = new TrackingNonSeekableStream(bytes, chunkSize: 2);
        using var reader = options.CreateReader(s1);
        var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
        err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.UnsupportedEncoding);
        AssertDiagnosticStability(reader, s1, err);

        using var s2 = new TrackingNonSeekableStream(bytes, chunkSize: 2);
        var desErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(s2, options));
        desErr.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.UnsupportedEncoding);
    }

    [Test]
    public async Task Default_UTF8_and_UTF16_policy_remains_unchanged_when_AllowLatin1AndWindows1252_is_enabled()
    {
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };

        // Undeclared UTF-8, declared UTF-8 (with/without BOM), UTF-16LE/BE (BOM + generic utf-16, no-BOM explicit)
        var validCases = new (byte[] Bytes, string Expected)[]
        {
            (StrictUtf8.GetBytes("<String>é😀</String>"), "é😀"),
            ([.. new UTF8Encoding(true, true).GetPreamble(), .. StrictUtf8.GetBytes("<?xml version='1.0' encoding='utf-8'?><String>é😀</String>")], "é😀"),
            ([.. new UnicodeEncoding(false, true, true).GetPreamble(), .. StrictUtf16Le.GetBytes("<?xml version='1.0' encoding='utf-16'?><String>é😀</String>")], "é😀"),
            ([.. new UnicodeEncoding(true, true, true).GetPreamble(), .. StrictUtf16Be.GetBytes("<?xml version='1.0' encoding='UTF-16'?><String>é😀</String>")], "é😀"),
            (StrictUtf16Le.GetBytes("<?xml version='1.0' encoding='utf-16le'?><String>é😀</String>"), "é😀"),
            (StrictUtf16Be.GetBytes("<?xml version='1.0' encoding='utf-16be'?><String>é😀</String>"), "é😀"),
        };

        foreach (var (bytes, expected) in validCases)
        {
            using var s = new TrackingNonSeekableStream(bytes, chunkSize: 1);
            (await Serializer.DeserializeAsync<string>(s, options)).ShouldBe(expected);
        }

        // Undeclared non-UTF-8 byte (0xE9) still fails strictly with InvalidEncoding + DecoderFallbackException.
        byte[] undeclaredLatin1 = [.. Encoding.ASCII.GetBytes("<String>"), 0xE9, .. Encoding.ASCII.GetBytes("</String>")];
        using (var s = new TrackingNonSeekableStream(undeclaredLatin1, chunkSize: 1))
        using (var reader = options.CreateReader(s))
        {
            var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
            var failure = err.InnerException.ShouldBeOfType<ParserFailure>();
            failure.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            failure.InnerException.ShouldBeOfType<DecoderFallbackException>();
            AssertDiagnosticStability(reader, s, err);
        }

        // Generic utf-16 without BOM still fails with InvalidEncoding.
        byte[] noBomUtf16 = StrictUtf16Le.GetBytes("<?xml version='1.0' encoding='utf-16'?><String>ok</String>");
        using (var s = new TrackingNonSeekableStream(noBomUtf16, chunkSize: 1))
        using (var reader = options.CreateReader(s))
        {
            var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
            err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.InvalidEncoding);
        }

        // TextReader is never re-decoded by AllowLatin1AndWindows1252=true.
        using (var textReader = options.CreateReader(new StringReader("<?xml version='1.0' encoding='windows-1252'?><String>€é</String>")))
        {
            string? text = null;
            while (textReader.Read()) if (textReader.NodeType == CoreXmlNodeType.Text) text = textReader.Value;
            text.ShouldBe("€é");
        }
    }
    [TestCase("iso-8859-1",false)]
    [TestCase("latin1",false)]
    [TestCase("windows-1252",true)]
    [TestCase("cp1252",true)]
    public async Task All_256_byte_values_match_XML10_section_2_2_legality_and_System_Xml_baseline(string declarationName, bool windows)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding expectedCodec = windows ? StrictWindows1252 : StrictLatin1;
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        var nativeSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

        byte[] textHeader = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><r>");
        byte[] textTrailer = Encoding.ASCII.GetBytes("</r>");
        byte[] attrHeader = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><r a='");
        byte[] attrTrailer = Encoding.ASCII.GetBytes("'/>");
        byte[] cdataHeader = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><r><![CDATA[");
        byte[] cdataTrailer = Encoding.ASCII.GetBytes("]]></r>");

        for (int b = 0; b <= 0xFF; b++)
        {
            byte raw = (byte)b;
            bool legalXml10Char = raw is 0x09 or 0x0A or 0x0D || raw >= 0x20;
            byte[] textDoc = [.. textHeader, raw, .. textTrailer];
            byte[] attrDoc = [.. attrHeader, raw, .. attrTrailer];
            byte[] cdataDoc = [.. cdataHeader, raw, .. cdataTrailer];

            if (!legalXml10Char)
            {
                // System.Xml.XmlReader rejects forbidden control bytes 0x00-0x08, 0x0B-0x0C, 0x0E-0x1F.
                ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => ReadNativeText(textDoc, nativeSettings));
                ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => ReadNativeAttribute(attrDoc, nativeSettings));

                foreach (byte[] doc in new[] { textDoc, attrDoc, cdataDoc })
                {
                    foreach (bool asynchronous in new[] { false, true })
                    {
                        using var stream = new TrackingNonSeekableStream(doc, chunkSize: 1);
                        using var reader = options.CreateReader(stream);
                        var err = asynchronous
                            ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { while (await reader.ReadAsync()) { } })
                            : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
                        var failure = err.InnerException.ShouldBeOfType<ParserFailure>();
                        failure.Code.ShouldBe(ParserErrorCode.MalformedSubset);
                        AssertDiagnosticStability(reader, stream, err);
                    }
                }
                continue;
            }

            // Legal XML 1.0 character: compare against System.Xml.XmlReader baseline and independent codec table.
            char decoded = expectedCodec.GetChars([raw])[0];
            string expectedText = raw == 0x0D ? "\n" : decoded.ToString();
            string expectedAttr = raw is 0x09 or 0x0A or 0x0D ? " " : decoded.ToString();

            // Skip '<' (0x3C) and '&' (0x26) in raw text/attribute markup.
            if (raw is not ((byte)'<' or (byte)'&'))
            {
                string nativeText = ReadNativeText(textDoc, nativeSettings);
                nativeText.ShouldBe(expectedText);

                foreach (bool asynchronous in new[] { false, true })
                {
                    using var stream = new TrackingNonSeekableStream(textDoc, chunkSize: 1);
                    using var reader = options.CreateReader(stream);
                    string actualText = await ReadStxTextAsync(reader, asynchronous);
                    actualText.ShouldBe(expectedText);
                }

                // Attribute values (avoid single-quote 0x27 in single-quoted attr)
                if (raw != (byte)'\'')
                {
                    string nativeAttr = ReadNativeAttribute(attrDoc, nativeSettings);
                    nativeAttr.ShouldBe(expectedAttr);

                    using var attrStream = new TrackingNonSeekableStream(attrDoc, chunkSize: 1);
                    using var attrReader = options.CreateReader(attrStream);
                    string actualAttr = ReadStxAttribute(attrReader);
                    actualAttr.ShouldBe(expectedAttr);
                }
            }

            // CDATA accepts '<', '&', '\'' too (only avoid ']' for raw 1-byte CDATA probe).
            if (raw != (byte)']')
            {
                string nativeCdata = ReadNativeCData(cdataDoc, nativeSettings);
                nativeCdata.ShouldBe(expectedText);

                using var cdataStream = new TrackingNonSeekableStream(cdataDoc, chunkSize: 1);
                using var cdataReader = options.CreateReader(cdataStream);
                string actualCdata = ReadStxCData(cdataReader);
                actualCdata.ShouldBe(expectedText);
            }
        }
    }

    [Test]
    public void Windows1252_C1_mappings_and_undefined_slots_decode_to_expected_Unicode_scalars()
    {
        // Spot-check all 32 bytes 0x80..0x9F explicitly without relying on baseline comparison alone.
        var expectedMap = new Dictionary<byte, char>
        {
            [0x80] = '\u20AC', [0x81] = '\u0081', [0x82] = '\u201A', [0x83] = '\u0192',
            [0x84] = '\u201E', [0x85] = '\u2026', [0x86] = '\u2020', [0x87] = '\u2021',
            [0x88] = '\u02C6', [0x89] = '\u2030', [0x8A] = '\u0160', [0x8B] = '\u2039',
            [0x8C] = '\u0152', [0x8D] = '\u008D', [0x8E] = '\u017D', [0x8F] = '\u008F',
            [0x90] = '\u0090', [0x91] = '\u2018', [0x92] = '\u2019', [0x93] = '\u201C',
            [0x94] = '\u201D', [0x95] = '\u2022', [0x96] = '\u2013', [0x97] = '\u2014',
            [0x98] = '\u02DC', [0x99] = '\u2122', [0x9A] = '\u0161', [0x9B] = '\u203A',
            [0x9C] = '\u0153', [0x9D] = '\u009D', [0x9E] = '\u017E', [0x9F] = '\u0178',
        };
        byte[] allC1 = [.. Enumerable.Range(0x80, 32).Select(i => (byte)i)];
        string expected = new string(allC1.Select(b => expectedMap[b]).ToArray());

        foreach (string decl in new[] { "windows-1252", "CP1252" })
        {
            byte[] bytes = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{decl}'?><String>"), .. allC1, .. Encoding.ASCII.GetBytes("</String>")];
            var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
            using var stream = new TrackingNonSeekableStream(bytes, chunkSize: 1);
            Serializer.Deserialize<string>(stream, options).ShouldBe(expected);
        }
    }
    [TestCase("iso-8859-1",false)]
    [TestCase("latin1",false)]
    [TestCase("windows-1252",true)]
    [TestCase("cp1252",true)]
    public async Task Short_reads_split_declarations_and_multikb_buffering_work_sync_and_async(string declarationName, bool windows)
    {
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };

        // Split declaration at every byte boundary, immediately followed by non-ASCII byte (0xE9 / 0x80)
        byte nonAscii = windows ? (byte)0x80 : (byte)0xE9;
        string expectedChar = windows ? "\u20AC" : "\u00E9";
        for (int padding = 0; padding < 10; padding++)
        {
            string decl = $"<?xml{new string(' ', padding + 1)}version='1.0' encoding='{declarationName}'?>";
            byte[] bytes = [.. Encoding.ASCII.GetBytes(decl + "<String>"), nonAscii, .. Encoding.ASCII.GetBytes("</String>")];
            foreach (int chunk in new[] { 1, 3 })
            {
                using var sSync = new TrackingNonSeekableStream(bytes, chunk);
                Serializer.Deserialize<string>(sSync, options).ShouldBe(expectedChar);
                sSync.Disposals.ShouldBe(0);

                using var sAsync = new TrackingNonSeekableStream(bytes, chunk);
                (await Serializer.DeserializeAsync<string>(sAsync, options)).ShouldBe(expectedChar);
                sAsync.Disposals.ShouldBe(0);
            }
        }

        // Multi-KB (> 8 KB) payload spanning multiple 4096-byte XmlStreamTextReader buffers (#423 cross-check).
        string unit = windows ? "€100—“ok”…" : "Café_naïve_ñ_ü_";
        byte[] unitBytes = (windows ? StrictWindows1252 : StrictLatin1).GetBytes(unit);
        int repeats = 700; // > 8 KB
        string expectedBody = string.Concat(Enumerable.Repeat(unit, repeats));
        byte[] largeBytes =
        [
            .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><String>"),
            .. Enumerable.Repeat(unitBytes, repeats).SelectMany(static b => b),
            .. Encoding.ASCII.GetBytes("</String>")
        ];

        foreach (int chunk in new[] { 1, 3, 7, 4096 })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new TrackingNonSeekableStream(largeBytes, chunk);
            using var reader = options.CreateReader(stream);
            string actual = await ReadStxTextAsync(reader, asynchronous);
            actual.ShouldBe(expectedBody);
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            stream.Disposals.ShouldBe(0);
        }
    }
    [TestCase("iso-8859-1",false)]
    [TestCase("windows-1252",true)]
    public async Task Large_valid_prefix_before_illegal_control_byte_reports_exact_fault_location(string declarationName, bool windows)
    {
        Encoding codec = windows ? StrictWindows1252 : StrictLatin1;
        string header = $"<?xml version=\"1.0\" encoding=\"{declarationName}\" standalone=\"yes\"?><r>";
        string unit = windows ? "Café_€100_0123456789_" : "Café_naïve_0123456789_";
        string prefix = string.Concat(Enumerable.Repeat(unit, 250)); // > 5000 chars (> 4096)
        byte[] bytes = [.. codec.GetBytes(header + prefix), 0x0B, .. Encoding.ASCII.GetBytes("</r>")];
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };

        foreach (int chunk in new[] { 3, 4096 })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new TrackingNonSeekableStream(bytes, chunk);
            using var reader = options.CreateReader(stream);
            var err = asynchronous
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { while (await reader.ReadAsync()) { } })
                : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });

            var failure = err.InnerException.ShouldBeOfType<ParserFailure>();
            failure.Code.ShouldBe(ParserErrorCode.MalformedSubset);
            err.LineNumber.ShouldBe(1);
            err.LinePosition.ShouldBe(header.Length + prefix.Length + 2);
            AssertDiagnosticStability(reader, stream, err);
            (await reader.ReadAsync()).ShouldBeFalse();
        }
    }
    [TestCase("iso-8859-1",false)]
    [TestCase("windows-1252",true)]
    public async Task Comments_processing_instructions_and_EOL_normalization_preserve_optional_encoding_semantics(string declarationName, bool windows)
    {
        Encoding codec = windows ? StrictWindows1252 : StrictLatin1;
        string sample = windows ? "€—“ok”" : "Café ñ";
        byte[] xmlBytes = codec.GetBytes(
            $"<?xml version=\"1.0\" encoding=\"{declarationName}\"?>" +
            $"<!--{sample}\r\nline2\rline3-->" +
            $"<?pi {sample}\r\ndata?>" +
            $"<r attr=\"{sample}\r\nx\ty\">{sample}\r\nbody\rend</r>");

        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        options.IsReadOnly.ShouldBeFalse();

        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new TrackingNonSeekableStream(xmlBytes, chunkSize: 3);
            using var reader = options.CreateReader(stream);
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.AllowLatin1AndWindows1252 = false);

            string? comment = null, piTarget = null, piValue = null, attr = null, text = null;
            while (asynchronous ? await reader.ReadAsync() : reader.Read())
            {
                switch (reader.NodeType)
                {
                    case CoreXmlNodeType.Comment: comment = reader.Value; break;
                    case CoreXmlNodeType.ProcessingInstruction: piTarget = reader.Name; piValue = reader.Value; break;
                    case CoreXmlNodeType.Element: attr = reader.GetAttribute("attr"); break;
                    case CoreXmlNodeType.Text: text = reader.Value; break;
                }
            }

            comment.ShouldBe($"{sample}\nline2\nline3");
            piTarget.ShouldBe("pi");
            piValue.ShouldBe($"{sample}\ndata");
            attr.ShouldBe($"{sample} x y");
            text.ShouldBe($"{sample}\nbody\nend");
            stream.Disposals.ShouldBe(0);
        }

        // Forbidden control byte inside comment or PI fails with MalformedSubset.
        foreach (byte bad in new byte[] { 0x00, 0x08, 0x0C, 0x1F })
        {
            byte[] badComment = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><!--"), bad, .. Encoding.ASCII.GetBytes("--><r/>")];
            byte[] badPi = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><?pi "), bad, .. Encoding.ASCII.GetBytes("?><r/>")];
            foreach (byte[] doc in new[] { badComment, badPi })
            {
                using var s = new TrackingNonSeekableStream(doc, chunkSize: 1);
                using var r = options.CreateReader(s);
                var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (r.Read()) { } });
                err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedSubset);
                AssertDiagnosticStability(r, s, err);
            }
        }
    }
    [TestCase("iso-8859-1",false)]
    [TestCase("latin1",false)]
    [TestCase("windows-1252",true)]
    [TestCase("cp1252",true)]
    public void Fourth_vs_Fifth_edition_rules_apply_consistently_with_optional_byte_encodings(string declarationName, bool windows)
    {
        Encoding codec = windows ? StrictWindows1252 : StrictLatin1;

        // 1. Common Latin-1 / Windows-1252 letter names (e.g. 'café' with 0xE9) succeed in both editions.
        byte[] commonNameDoc = codec.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><café a·b='1'/>");
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        {
            var opts = new XmlSerializerOptions { XmlEdition = edition, AllowLatin1AndWindows1252 = true };
            using var reader = opts.CreateReader(new TrackingNonSeekableStream(commonNameDoc, chunkSize: 1));
            reader.Read().ShouldBeTrue(); // XmlDeclaration
            reader.Read().ShouldBeTrue(); // <café>
            reader.Name.ShouldBe("café");
            reader.GetAttribute("a·b").ShouldBe("1");
            reader.Read().ShouldBeFalse();
        }

        // 2. Fifth-only NameChars decoded from Windows-1252 (0x88 -> U+02C6 'ˆ', 0x98 -> U+02DC '˜') succeed in Fifth, fail in Fourth.
        if (windows)
        {
            foreach (byte fifthOnlyByte in new byte[] { 0x88, 0x98 })
            {
                byte[] fifthNameDoc =
                [
                    .. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declarationName}'?><a"),
                    fifthOnlyByte,
                    .. Encoding.ASCII.GetBytes("/>")
                ];
                var fifthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth, AllowLatin1AndWindows1252 = true };
                using (var r5 = fifthOpts.CreateReader(new TrackingNonSeekableStream(fifthNameDoc, chunkSize: 1)))
                {
                    r5.Read().ShouldBeTrue();
                    r5.Read().ShouldBeTrue();
                    r5.Read().ShouldBeFalse();
                }

                var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, AllowLatin1AndWindows1252 = true };
                using var s4 = new TrackingNonSeekableStream(fifthNameDoc, chunkSize: 1);
                using var r4 = fourthOpts.CreateReader(s4);
                var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (r4.Read()) { } });
                err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedSubset);
                AssertDiagnosticStability(r4, s4, err);
            }
        }

        // 3. XML declaration version='1.1' with optional encoding is rejected in Fourth Edition, accepted in Fifth Edition.
        byte[] v11Doc = codec.GetBytes($"<?xml version='1.1' encoding='{declarationName}'?><String>é</String>");
        Serializer.Deserialize<string>(
            new TrackingNonSeekableStream(v11Doc, 1),
            new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth, AllowLatin1AndWindows1252 = true }).ShouldBe("é");

        using var sFourthV11 = new TrackingNonSeekableStream(v11Doc, 1);
        using var rFourthV11 = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, AllowLatin1AndWindows1252 = true }.CreateReader(sFourthV11);
        var v11Err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (rFourthV11.Read()) { } });
        v11Err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedDocument);
        AssertDiagnosticStability(rFourthV11, sFourthV11, v11Err);
    }

    private static byte[] EncodeDeclarationDocument(string signatureKind, string declarationName)
    {
        string xml = $"<?xml version='1.0' encoding='{declarationName}'?><String>ok</String>";
        return signatureKind switch
        {
            "none" => Encoding.ASCII.GetBytes(xml),
            "utf-8-bom" => [.. new UTF8Encoding(true, true).GetPreamble(), .. StrictUtf8.GetBytes(xml)],
            "utf-16le-bom" => [.. new UnicodeEncoding(false, true, true).GetPreamble(), .. StrictUtf16Le.GetBytes(xml)],
            "utf-16be-bom" => [.. new UnicodeEncoding(true, true, true).GetPreamble(), .. StrictUtf16Be.GetBytes(xml)],
            "utf-16le-nobom" => StrictUtf16Le.GetBytes(xml),
            "utf-16be-nobom" => StrictUtf16Be.GetBytes(xml),
            "utf-32le-bom" => [.. new UTF32Encoding(false, true, true).GetPreamble(), .. new UTF32Encoding(false, false, true).GetBytes(xml)],
            "utf-32be-bom" => [.. new UTF32Encoding(true, true, true).GetPreamble(), .. new UTF32Encoding(true, false, true).GetBytes(xml)],
            "utf-32le-nobom" => new UTF32Encoding(false, false, true).GetBytes(xml),
            "utf-32be-nobom" => new UTF32Encoding(true, false, true).GetBytes(xml),
            _ => throw new ArgumentOutOfRangeException(nameof(signatureKind))
        };
    }

    private static void AssertDiagnosticStability(CoreXmlReader reader, TrackingNonSeekableStream stream, XmlProcessingException err)
    {
        (err.LineNumber > 0).ShouldBeTrue();
        (err.LinePosition > 0).ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Name.ShouldBe("");
        reader.AttributeCount.ShouldBe(0);
        int readsAtFailure = stream.Reads;
        reader.Read().ShouldBeFalse();
        stream.Reads.ShouldBe(readsAtFailure);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        stream.Disposals.ShouldBe(0);
        stream.Seeks.ShouldBe(0);
        stream.CanRead.ShouldBeTrue();
    }

    private static string ReadNativeText(byte[] bytes, XmlReaderSettings settings)
    {
        using var ms = new MemoryStream(bytes);
        using var reader = XmlReader.Create(ms, settings);
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.Whitespace)
                return reader.Value;
        return "";
    }

    private static string ReadNativeCData(byte[] bytes, XmlReaderSettings settings)
    {
        using var ms = new MemoryStream(bytes);
        using var reader = XmlReader.Create(ms, settings);
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.CDATA)
                return reader.Value;
        return "";
    }

    private static string ReadNativeAttribute(byte[] bytes, XmlReaderSettings settings)
    {
        using var ms = new MemoryStream(bytes);
        using var reader = XmlReader.Create(ms, settings);
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element)
                return reader.GetAttribute("a") ?? "";
        return "";
    }

    private static async Task<string> ReadStxTextAsync(CoreXmlReader reader, bool asynchronous)
    {
        var sb = new StringBuilder();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                sb.Append(reader.Value);
        }
        return sb.ToString();
    }

    private static string ReadStxCData(CoreXmlReader reader)
    {
        while (reader.Read())
            if (reader.NodeType == CoreXmlNodeType.CDATA)
                return reader.Value;
        return "";
    }

    private static string ReadStxAttribute(CoreXmlReader reader)
    {
        while (reader.Read())
            if (reader.NodeType == CoreXmlNodeType.Element)
                return reader.GetAttribute("a") ?? "";
        return "";
    }

    private sealed class TrackingNonSeekableStream(byte[] bytes, int chunkSize) : Stream
    {
        private int _position;
        public int Reads { get; private set; }
        public int Seeks { get; private set; }
        public int Disposals { get; private set; }

        public override bool CanRead => Disposals == 0;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            int toCopy = Math.Min(Math.Min(count, chunkSize), bytes.Length - _position);
            if (toCopy <= 0) return 0;
            Array.Copy(bytes, _position, buffer, offset, toCopy);
            _position += toCopy;
            return toCopy;
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            int toCopy = Math.Min(Math.Min(buffer.Length, chunkSize), bytes.Length - _position);
            if (toCopy <= 0) return 0;
            bytes.AsSpan(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            Reads++;
            int toCopy = Math.Min(Math.Min(buffer.Length, chunkSize), bytes.Length - _position);
            if (toCopy <= 0) return 0;
            bytes.AsSpan(_position, toCopy).CopyTo(buffer.Span);
            _position += toCopy;
            return toCopy;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposals++;
            base.Dispose(disposing);
        }
    }
}
