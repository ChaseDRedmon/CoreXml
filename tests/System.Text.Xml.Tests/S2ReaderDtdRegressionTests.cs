using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class S2ReaderDtdRegressionTests
{
    // #417: DTD default-attribute amplification must be charged against CharacterBudget.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dtd_default_attribute_amplification_trips_entity_and_document_budgets(bool bytes)
    {
        var attlist = new StringBuilder();
        for (int i = 0; i < 100; i++)
            attlist.Append(System.Globalization.CultureInfo.InvariantCulture, $" a{i} CDATA 'value{i:D2}'");
        string elements = string.Concat(Enumerable.Repeat("<e/>", 200));
        string xml = $"<!DOCTYPE r [<!ATTLIST e{attlist}>]><r>{elements}</r>";

        // Default attributes add 100 * 200 * (~11 chars) > 200,000 chars even though raw XML is small.
        var entityOptions = new XmlSerializerOptions
        {
            AllowDtd = true,
            MaxCharactersInDocument = 1_000_000,
            MaxCharactersFromEntities = 10_000
        };
        var entityError = Assert.Throws<XmlProcessingException>(() => DrainPublic(xml, entityOptions, bytes));
        Assert.Equal(ParserErrorCode.EntityLimit, Assert.IsType<ParserFailure>(entityError.InnerException).Code);

        var docOptions = new XmlSerializerOptions
        {
            AllowDtd = true,
            MaxCharactersInDocument = xml.Length + 5_000,
            MaxCharactersFromEntities = 1_000_000
        };
        var docError = Assert.Throws<XmlProcessingException>(() => DrainPublic(xml, docOptions, bytes));
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.IsType<ParserFailure>(docError.InnerException).Code);
    }

    [Fact]
    public void Dtd_default_attributes_with_and_without_unresolved_references_enforce_public_guard()
    {
        // Normal defaults (ValueParts is null) succeed without allocating attribute value nodes during Read().
        string okXml = "<!DOCTYPE r [<!ATTLIST e a CDATA 'one' b CDATA 'two'>]><r><e/><e a='override'/></r>";
        var okOptions = new XmlSerializerOptions { AllowDtd = true };
        using (var reader = okOptions.CreateReader(new StringReader(okXml)))
        {
            Assert.True(reader.Read()); // DocumentType
            Assert.True(reader.Read()); // <r>
            Assert.True(reader.Read()); // <e/>
            Assert.Equal("e", reader.Name);
            Assert.Equal(2, reader.AttributeCount);
            Assert.Equal("one", reader.GetAttribute("a"));
            Assert.Equal("two", reader.GetAttribute("b"));
            Assert.True(reader.Read()); // <e a='override'/>
            Assert.Equal("override", reader.GetAttribute("a"));
            Assert.Equal("two", reader.GetAttribute("b"));
        }

        // Default with unresolved entity reference (ValueParts is not null) is still rejected by DepthLimitedXmlReader.
        string badXml = "<!DOCTYPE r [<!ENTITY % p ''>%p;<!ATTLIST e a CDATA '&missing;'>]><r><e/></r>";
        var badOptions = new XmlSerializerOptions { AllowDtd = true };
        using var badReader = badOptions.CreateReader(new StringReader(badXml));
        Assert.True(badReader.Read()); // DocumentType
        Assert.True(badReader.Read()); // <r>
        var err = Assert.Throws<XmlProcessingException>(() => badReader.Read());
        Assert.StartsWith("Unexpanded XML entity references cannot be consumed as complete values.", err.Message);
        Assert.Equal(CoreXmlReadState.Error, badReader.ReadState);
    }

    // #418: EMPTY elements containing empty internal general entity references violate VC: Element Valid.
    [Theory]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;</e>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''><!ENTITY outer '&empty;'>]><e>&outer;</e>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;<!--c--></e>", "ElementValid")]
    [InlineData("<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY><!ENTITY empty ''>]><r><e>&empty;</e></r>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e></e>", null)]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e/>", null)]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY>]><e><!--c--></e>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY>]><e> </e>", "ElementValid")]
    public void Empty_element_with_empty_entity_reference_fails_element_valid(string xml, string? expectedRule)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (int chunk in new[] { 1, 7, int.MaxValue })
        {
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            XmlDtdValidationResult result;
            if (bytes)
            {
                using var stream = new P3InternalDtdValidationTests.BorrowedStream(Encoding.UTF8.GetBytes(xml), chunk);
                result = options.ValidateInternalDtd(stream);
            }
            else
            {
                using var text = new P3InternalDtdValidationTests.BorrowedText(xml, chunk);
                result = options.ValidateInternalDtd(text);
            }

            Assert.Equal(expectedRule is null ? XmlDtdValidity.Valid : XmlDtdValidity.Invalid, result.Validity);
            Assert.True(result.ReachedEndOfFile);
            Assert.True(result.IsComplete);
            Assert.Equal(expectedRule, result.Rule);
            if (expectedRule is not null)
            {
                Assert.True(result.LineNumber > 0);
                Assert.True(result.LinePosition > 0);
            }
        }
    }

    // #419: CandidateXmlReader.Value does not mutate _node.Attributes, and ReadValueChunk checks surrogates before CopyTo.
    [Fact]
    public void Candidate_attribute_remains_immutable_after_partial_chunks_and_value_read()
    {
        using var reader = new CandidateXmlReader(new StringReader("<r a='abcdef' b='1234'/>"), historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.True(reader.MoveToAttribute("a"));
        char[] buf = new char[2];
        Assert.Equal(2, reader.ReadValueChunk(buf, 0, 2));
        Assert.Equal("ab", new string(buf));
        Assert.Equal("cdef", reader.Value);
        Assert.Equal("cdef", reader.Value);
        Assert.Equal(2, reader.ReadValueChunk(buf, 0, 2));
        Assert.Equal("cd", new string(buf));
        Assert.Equal("ef", reader.Value);

        // Backing attribute must remain intact across all navigation routes.
        Assert.True(reader.MoveToElement());
        Assert.Equal("abcdef", reader.GetAttribute("a"));
        Assert.Equal("abcdef", reader.GetAttribute(0));
        Assert.Equal("abcdef", reader.GetAttribute("a", ""));
        Assert.True(reader.MoveToAttribute("a"));
        Assert.Equal("abcdef", reader.Value);
        Assert.True(reader.ReadAttributeValue());
        Assert.Equal("abcdef", reader.Value);
        Assert.True(reader.MoveToAttribute("b"));
        Assert.Equal("1234", reader.Value);
        Assert.True(reader.MoveToAttribute("a"));
        Assert.Equal("abcdef", reader.Value);
    }

    [Fact]
    public void Candidate_read_value_chunk_does_not_clobber_buffer_on_surrogate_boundary_or_throw()
    {
        foreach (string xml in new[] { "<r>a😀</r>", "<r a='a😀'/>" })
        {
            using var reader = new CandidateXmlReader(new StringReader(xml), historicalExperimentalSemantics: true);
            Assert.True(reader.Read());
            if (xml.Contains("a='")) Assert.True(reader.MoveToAttribute("a"));
            else Assert.True(reader.Read());

            char[] buf = ['#', '#', '#'];
            Assert.Equal(1, reader.ReadValueChunk(buf, 0, 2));
            Assert.Equal(new[] { 'a', '#', '#' }, buf);

            char[] tiny = ['#'];
            var err = Assert.Throws<ParserFailure>(() => reader.ReadValueChunk(tiny, 0, 1));
            Assert.Equal(ParserErrorCode.ValueChunkCapacity, err.Code);
            Assert.Equal(['#'], tiny);
        }
    }

    // #420: DepthLimitedXmlReader faults inner CandidateXmlReader and preserves line/position on guard failures.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DepthLimitedXmlReader_faults_inner_reader_and_hides_rejected_node_state(bool bytes, bool asynchronous)
    {
        // 1. Unresolved entity reference in attribute
        {
            const string xml = "<!DOCTYPE r [<!ENTITY % p ''>%p;]><r a='hello &undeclared; world'/>";
            var options = new XmlSerializerOptions { AllowDtd = true };
            options.MakeReadOnly();
            using var inner = bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: true)
                : new CandidateXmlReader(new StringReader(xml), allowDtd: true);
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            Assert.True(asynchronous ? await guarded.ReadAsync() : guarded.Read()); // DocumentType

            var err = asynchronous
                ? await Assert.ThrowsAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : Assert.Throws<XmlProcessingException>(() => guarded.Read());
            Assert.True(err.LineNumber > 0);
            Assert.True(err.LinePosition > 0);
            AssertFaultedState(guarded, inner, err.LineNumber, err.LinePosition);
        }

        // 2. MaxDepth exceeded
        {
            const string xml = "<r><child a='secret'/></r>";
            var options = new XmlSerializerOptions { MaxDepth = 1 };
            options.MakeReadOnly();
            using var inner = bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                : new CandidateXmlReader(new StringReader(xml));
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            Assert.True(asynchronous ? await guarded.ReadAsync() : guarded.Read()); // <r>

            var err = asynchronous
                ? await Assert.ThrowsAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : Assert.Throws<XmlProcessingException>(() => guarded.Read());
            Assert.Equal(1, err.LineNumber);
            Assert.Equal(4, err.LinePosition);
            AssertFaultedState(guarded, inner, 1, 4);
        }

        // 3. Reserved xmlns element prefix
        {
            const string xml = "<r><xmlns:x a='secret'/></r>";
            var options = new XmlSerializerOptions();
            options.MakeReadOnly();
            using var inner = bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                : new CandidateXmlReader(new StringReader(xml));
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            Assert.True(asynchronous ? await guarded.ReadAsync() : guarded.Read()); // <r>

            var err = asynchronous
                ? await Assert.ThrowsAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : Assert.Throws<XmlProcessingException>(() => guarded.Read());
            Assert.True(err.LineNumber > 0);
            Assert.True(err.LinePosition > 0);
            AssertFaultedState(guarded, inner, err.LineNumber, err.LinePosition);
        }

        static void AssertFaultedState(DepthLimitedXmlReader guarded, CandidateXmlReader inner, int line, int pos)
        {
            Assert.Equal(CoreXmlReadState.Error, guarded.ReadState);
            Assert.Equal(CoreXmlReadState.Error, inner.ReadState);
            Assert.Equal(CoreXmlNodeType.None, guarded.NodeType);
            Assert.Equal(CoreXmlNodeType.None, inner.NodeType);
            Assert.Equal("", guarded.Name);
            Assert.Equal("", inner.Value);
            Assert.Throws<XmlProcessingException>(() => guarded.Value);
            Assert.Equal(0, guarded.AttributeCount);
            Assert.Null(guarded.GetAttribute("a"));
            Assert.Null(guarded.LookupNamespace("x"));
            Assert.False(guarded.MoveToFirstAttribute());
            Assert.False(guarded.MoveToElement());
            Assert.False(guarded.ReadAttributeValue());
            Assert.True(guarded.HasLineInfo());
            Assert.Equal(line, guarded.LineNumber);
            Assert.Equal(pos, guarded.LinePosition);
            guarded.Close();
            Assert.Equal(CoreXmlReadState.Closed, guarded.ReadState);
            Assert.False(guarded.HasLineInfo());
            Assert.Equal(0, guarded.LineNumber);
            Assert.Equal(0, guarded.LinePosition);
        }
    }

    // #421: CoreXmlSubtreeReader state properties and _nsIncReadOffset reset.
    [Theory]
    [InlineData("<doc xmlns:p='urn:p'><p:sub/></doc>")]
    [InlineData("<doc xmlns:p='urn:p'><p:sub a='1'/></doc>")]
    public void SubtreeReader_synthetic_xmlns_and_boundary_states_do_not_leak_parent(string xml)
    {
        using var owned = new XmlSerializerOptions().CreateReader(new StringReader(xml));
        Assert.True(owned.Read()); // <doc>
        Assert.True(owned.Read()); // <p:sub>

        using (var subOwned = owned.ReadSubtree())
        {
            // Initial state
            Assert.Equal(0, subOwned.Depth);
            Assert.False(subOwned.IsEmptyElement);
            Assert.False(subOwned.HasValue);
            Assert.False(subOwned.IsDefault);
            Assert.Equal('"', subOwned.QuoteChar);

            // Root element of subtree
            Assert.True(subOwned.Read());
            Assert.Equal(0, subOwned.Depth);
            Assert.True(subOwned.IsEmptyElement);
            Assert.False(subOwned.HasValue);

            // Synthetic xmlns:p attribute
            Assert.True(subOwned.MoveToAttribute("xmlns:p"));
            Assert.Equal(1, subOwned.Depth);
            Assert.True(subOwned.HasValue);
            Assert.False(subOwned.IsEmptyElement);
            Assert.False(subOwned.IsDefault);
            Assert.Equal('"', subOwned.QuoteChar);

            // ReadValueChunk on synthetic attribute, then ReadAttributeValue resets _nsIncReadOffset
            char[] ownedBuf = new char[5];
            Assert.Equal(5, subOwned.ReadValueChunk(ownedBuf, 0, 5));
            Assert.Equal("urn:p", new string(ownedBuf));

            Assert.True(subOwned.ReadAttributeValue());
            Assert.Equal(CoreXmlNodeType.Text, subOwned.NodeType);
            Assert.Equal(2, subOwned.Depth);
            Assert.True(subOwned.HasValue);
            Assert.False(subOwned.IsEmptyElement);
            Assert.False(subOwned.IsDefault);
            Assert.Equal('"', subOwned.QuoteChar);

            Array.Clear(ownedBuf);
            Assert.Equal(5, subOwned.ReadValueChunk(ownedBuf, 0, 5));
            Assert.Equal("urn:p", new string(ownedBuf));

            // MoveToFirstAttribute when native attribute exists must not leak synthetic Depth
            if (xml.Contains("a='1'"))
            {
                Assert.True(subOwned.MoveToFirstAttribute());
                Assert.Equal("a", subOwned.Name);
                Assert.Equal(1, subOwned.Depth);
                Assert.True(subOwned.HasValue);
                Assert.False(subOwned.IsEmptyElement);
                Assert.Equal('\'', subOwned.QuoteChar);
            }

            // EndOfFile & Closed never produce negative Depth even after parent advances
            Assert.False(subOwned.Read());
            Assert.Equal(0, subOwned.Depth);
            Assert.False(subOwned.IsEmptyElement);
            Assert.False(subOwned.HasValue);

            subOwned.Close();
            Assert.Equal(0, subOwned.Depth);

            Assert.True(owned.Read()); // </doc> at depth 0 (< _initialDepth=1)
            Assert.Equal(0, subOwned.Depth);
            Assert.False(owned.Read()); // EOF at depth 0
            Assert.Equal(0, subOwned.Depth);
        }

        // State.Error also reports Depth == 0 and IsEmptyElement == false
        using var errParent = new XmlSerializerOptions().CreateReader(new StringReader("<doc><sub/></doc>"));
        Assert.True(errParent.Read()); // <doc>
        Assert.True(errParent.Read()); // <sub/>
        using var errSub = errParent.ReadSubtree();
        Assert.True(errSub.Read());
        Assert.Throws<InvalidOperationException>(() => errSub.ReadContentAsInt());
        Assert.Equal(CoreXmlReadState.Error, errSub.ReadState);
        Assert.Equal(0, errSub.Depth);
        Assert.False(errSub.IsEmptyElement);
        Assert.False(errSub.HasValue);
    }

    // #422: BOM conflict for windows-1252 / cp1252 throws InvalidEncoding even when AllowLatin1AndWindows1252 is false.
    [Theory]
    [InlineData("utf-8", "windows-1252")]
    [InlineData("utf-8", "cp1252")]
    [InlineData("utf-16le", "windows-1252")]
    [InlineData("utf-16be", "cp1252")]
    public void Windows1252_bom_conflict_reports_InvalidEncoding_even_when_disabled(string bomCodec, string declared)
    {
        Encoding encoding = bomCodec switch
        {
            "utf-8" => new UTF8Encoding(true, true),
            "utf-16le" => new UnicodeEncoding(false, true, true),
            "utf-16be" => new UnicodeEncoding(true, true, true),
            _ => throw new ArgumentOutOfRangeException(nameof(bomCodec))
        };
        byte[] payload = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declared}'?><a/>")).ToArray();

        // Public reader (strictUtf8Utf16: true, allowLatin1AndWindows1252: false)
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = false };
        using var publicReader = options.CreateReader(new MemoryStream(payload));
        var publicErr = Assert.Throws<XmlProcessingException>(() => { while (publicReader.Read()) { } });
        Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.IsType<ParserFailure>(publicErr.InnerException).Code);

        // Direct CandidateXmlReader (both strictUtf8Utf16 = true and false)
        foreach (bool strict in new[] { true, false })
        {
            using var candidate = new CandidateXmlReader(new MemoryStream(payload), strictUtf8Utf16: strict, allowLatin1AndWindows1252: false, historicalExperimentalSemantics: !strict);
            var err = Assert.Throws<ParserFailure>(() => { while (candidate.Read()) { } });
            Assert.Equal(ParserErrorCode.InvalidEncoding, err.Code);
        }
    }

    [Theory]
    [InlineData("windows-1252")]
    [InlineData("cp1252")]
    public void Windows1252_without_bom_reports_UnsupportedEncoding_when_disabled(string declared)
    {
        byte[] payload = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declared}'?><a/>");
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = false };
        using var publicReader = options.CreateReader(new MemoryStream(payload));
        var publicErr = Assert.Throws<XmlProcessingException>(() => { while (publicReader.Read()) { } });
        Assert.Equal(ParserErrorCode.UnsupportedEncoding, Assert.IsType<ParserFailure>(publicErr.InnerException).Code);
    }

    // #423: Bulk decoding across UTF-8, UTF-16LE/BE, UTF-32LE/BE, ISO-8859-1, Windows-1252, and ASCII.
    [Theory]
    [InlineData("utf-8", 1)]
    [InlineData("utf-8", 3)]
    [InlineData("utf-8", 4096)]
    [InlineData("utf-16le", 1)]
    [InlineData("utf-16le", 3)]
    [InlineData("utf-16le", 4096)]
    [InlineData("utf-16be", 1)]
    [InlineData("utf-16be", 3)]
    [InlineData("utf-16be", 4096)]
    [InlineData("utf-32le", 3)]
    [InlineData("utf-32be", 3)]
    [InlineData("iso-8859-1", 7)]
    [InlineData("windows-1252", 7)]
    [InlineData("us-ascii", 7)]
    public async Task Bulk_stream_decoding_preserves_multikb_payloads_across_splits_and_async(string codec, int chunk)
    {
        string body = codec switch
        {
            "us-ascii" => string.Concat(Enumerable.Repeat("ASCII_0123456789_payload!", 500)),
            "iso-8859-1" => string.Concat(Enumerable.Repeat("Café_naïve_résumé_0123456789!", 400)),
            "windows-1252" => string.Concat(Enumerable.Repeat("Price:\u20AC100 \u201Cquoted\u201D \u2014 dash!", 400)),
            _ => string.Concat(Enumerable.Repeat("Hello日本語😀🎉éüñ0123456789!", 400))
        };
        string xml = $"<?xml version='1.0' encoding='{codec}'?><r>{body}</r>";
        Encoding encoding = codec switch
        {
            "utf-8" => new UTF8Encoding(false, true),
            "utf-16le" => new UnicodeEncoding(false, false, true),
            "utf-16be" => new UnicodeEncoding(true, false, true),
            "utf-32le" => new UTF32Encoding(false, false, true),
            "utf-32be" => new UTF32Encoding(true, false, true),
            "iso-8859-1" => Encoding.Latin1,
            "windows-1252" => CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!,
            "us-ascii" => Encoding.ASCII,
            _ => throw new ArgumentOutOfRangeException(nameof(codec))
        };
        byte[] bytes = encoding.GetBytes(xml);

        foreach (int bufferSize in new[] { 1, 2, 7, 4096 })
        foreach (bool asynchronous in new[] { false, true })
        {
            using var stream = new ChunkedStream(bytes, chunk);
            using var reader = new CandidateXmlReader(stream, allowLatin1AndWindows1252: true, bufferSize: bufferSize, historicalExperimentalSemantics: true);
            string? text = null;
            while (asynchronous ? await reader.ReadAsync() : reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Text) text = reader.Value;
            }
            Assert.Equal(body, text);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("utf-8", "FF")]
    [InlineData("us-ascii", "80")]
    [InlineData("utf-16le", "00D84100")]
    [InlineData("utf-16be", "D8000041")]
    [InlineData("utf-16le", "00DC")]
    [InlineData("utf-32le", "00001100")]
    [InlineData("utf-32be", "00110000")]
    public void Bulk_stream_decoding_preserves_exact_fault_location_after_large_valid_prefix(string codec, string invalidHex)
    {
        string prefixText = string.Concat(Enumerable.Repeat("valid_prefix_1234567890_", 250)); // 6000 chars (> 4096)
        string header = $"<?xml version='1.0' encoding='{codec}'?><r>";
        Encoding encoding = codec switch
        {
            "utf-8" => new UTF8Encoding(false, true),
            "us-ascii" => Encoding.ASCII,
            "windows-1252" => CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!,
            "utf-16le" => new UnicodeEncoding(false, false, true),
            "utf-16be" => new UnicodeEncoding(true, false, true),
            "utf-32le" => new UTF32Encoding(false, false, true),
            "utf-32be" => new UTF32Encoding(true, false, true),
            _ => throw new ArgumentOutOfRangeException(nameof(codec))
        };
        byte[] bytes = [.. encoding.GetBytes(header + prefixText), .. Convert.FromHexString(invalidHex)];

        foreach (int bufferSize in new[] { 1, 7, 4096 })
        {
            using var reader = new CandidateXmlReader(new MemoryStream(bytes), allowLatin1AndWindows1252: true, bufferSize: bufferSize, historicalExperimentalSemantics: true);
            var err = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(ParserErrorCode.InvalidEncoding, err.Code);
            Assert.IsType<DecoderFallbackException>(err.InnerException);
            Assert.Equal(1, err.Location.Line);
            Assert.Equal(header.Length + prefixText.Length + 1, err.Location.Column);
        }
    }

    // Gate 2 adversarial probes (#417-#423)

    // #417: Default-limit 10,000-attribute amplification must trip EntityLimit cleanly without O(N^2) blowup.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dtd_ten_thousand_default_attributes_trip_default_entity_budget_quickly(bool asynchronous)
    {
        var attlist = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
            attlist.Append(System.Globalization.CultureInfo.InvariantCulture, $" a{i} CDATA 'x'");
        string elements = string.Concat(Enumerable.Repeat("<e/>", 500));
        string xml = $"<!DOCTYPE r [<!ATTLIST e{attlist}>]><r>{elements}</r>";

        var options = new XmlSerializerOptions { AllowDtd = true }; // default 16 MiB doc / 1 MiB entity
        using var reader = options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        var err = asynchronous
            ? await Assert.ThrowsAsync<XmlProcessingException>(async () => { while (await reader.ReadAsync()) { } })
            : Assert.Throws<XmlProcessingException>(() => { while (reader.Read()) { } });
        Assert.Equal(ParserErrorCode.EntityLimit, Assert.IsType<ParserFailure>(err.InnerException).Code);
    }

    // #418: Nested empty-entity references and repeated empty-entity references in EMPTY elements fail ElementValid.
    [Theory]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;&empty;</e>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ELEMENT a EMPTY><!ENTITY empty ''>]><e><a>&empty;</a></e>", "ElementValid")]
    [InlineData("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY % p ''>%p;<!ENTITY empty ''>]><e>&empty;</e>", "ElementValid")]
    public void Empty_element_nested_and_repeated_empty_entities_fail_element_valid(string xml, string expectedRule)
    {
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(new StringReader(xml));
        Assert.Equal(XmlDtdValidity.Invalid, result.Validity);
        Assert.Equal(expectedRule, result.Rule);
    }

    // #419: Entity-bearing attributes remain immutable after partial ReadValueChunk -> Value -> navigation.
    [Fact]
    public void Candidate_entity_bearing_attributes_remain_immutable_after_partial_chunks_and_value()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY % p ''>%p;<!ENTITY e 'cd'>]><r a='ab&e;ef' b='ab&missing;ef'/>";
        using var reader = new CandidateXmlReader(new StringReader(xml), allowDtd: true, eventObservation: true);
        while (reader.Read() && reader.NodeType != CoreXmlNodeType.Element) { }

        // Expanded entity attribute 'a'
        Assert.True(reader.MoveToAttribute("a"));
        char[] buf = new char[2];
        Assert.Equal(2, reader.ReadValueChunk(buf, 0, 2));
        Assert.Equal("ab", new string(buf));
        Assert.Equal("cdef", reader.Value);
        Assert.True(reader.MoveToElement());
        Assert.Equal("abcdef", reader.GetAttribute("a"));
        Assert.True(reader.MoveToAttribute("a"));
        Assert.True(reader.ReadAttributeValue());
        Assert.Equal("abcdef", reader.Value);

        // Unresolved entity attribute 'b'
        Assert.True(reader.MoveToAttribute("b"));
        Assert.True(reader.ReadAttributeValue()); // "ab"
        char[] one = new char[1];
        Assert.Equal(1, reader.ReadValueChunk(one, 0, 1));
        Assert.Equal('a', one[0]);
        Assert.Equal("b", reader.Value);
        Assert.True(reader.ReadAttributeValue()); // EntityReference("missing")
        Assert.Equal(CoreXmlNodeType.EntityReference, reader.NodeType);
        Assert.True(reader.ReadAttributeValue()); // "ef"
        Assert.Equal(1, reader.ReadValueChunk(one, 0, 1));
        Assert.Equal('e', one[0]);
        Assert.Equal("f", reader.Value);
        Assert.True(reader.MoveToAttribute("b"));
        Assert.True(reader.ReadAttributeValue());
        Assert.Equal("ab", reader.Value);
    }

    // #420: DepthLimitedXmlReader refuses/hides all rejected values after guard failures and preserves location on ReadAsync/Read.
    [Fact]
    public async Task DepthLimitedXmlReader_post_fault_refuses_read_async_and_hides_default_namespace()
    {
        const string xml = "<r xmlns='urn:default' xmlns:x='urn:x'><child secret='1'/></r>";
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        options.MakeReadOnly();
        using var inner = new CandidateXmlReader(new StringReader(xml));
        using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
        Assert.True(await guarded.ReadAsync()); // <r>
        var err = await Assert.ThrowsAsync<XmlProcessingException>(async () => await guarded.ReadAsync());
        Assert.Equal(1, err.LineNumber);
        Assert.Equal(40, err.LinePosition);
        Assert.Equal(CoreXmlReadState.Error, guarded.ReadState);
        Assert.False(guarded.Read());
        Assert.False(await guarded.ReadAsync());
        Assert.Equal("", guarded.LookupNamespace(""));
        Assert.Null(guarded.LookupNamespace("x"));
        Assert.Null(guarded.GetAttribute("secret"));
        Assert.Throws<ArgumentOutOfRangeException>(() => guarded.GetAttribute(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => guarded.MoveToAttribute(0));
        Assert.False(guarded.MoveToNextAttribute());
        Assert.Equal(1, guarded.LineNumber);
        Assert.Equal(40, guarded.LinePosition);
    }

    // #421: CoreXmlSubtreeReader differential parity against System.Xml.XmlReader and Error-state Depth invariant.
    [Fact]
    public void SubtreeReader_matches_native_MoveToFirstAttribute_and_never_returns_negative_depth_on_parent_fault()
    {
        const string xml = "<doc xmlns:p='urn:p'><p:sub a='1' b='2'/></doc>";
        using var nativeParent = XmlReader.Create(new StringReader(xml));
        Assert.True(nativeParent.Read());
        Assert.True(nativeParent.Read());
        using var nativeSub = nativeParent.ReadSubtree();
        Assert.True(nativeSub.Read());
        Assert.True(nativeSub.MoveToAttribute("xmlns:p"));
        Assert.True(nativeSub.MoveToFirstAttribute());
        Assert.Equal("a", nativeSub.Name);
        Assert.False(nativeSub.MoveToNextAttribute());

        using var stxParent = new XmlSerializerOptions().CreateReader(new StringReader(xml));
        Assert.True(stxParent.Read());
        Assert.True(stxParent.Read());
        using var stxSub = stxParent.ReadSubtree();
        Assert.True(stxSub.Read());
        Assert.True(stxSub.MoveToAttribute("xmlns:p"));
        Assert.True(stxSub.MoveToFirstAttribute());
        Assert.Equal("a", stxSub.Name);
        Assert.False(stxSub.MoveToNextAttribute());

        // When parent DepthLimitedXmlReader faults during subtree Read(), ReadState is Error and Depth must be 0 (never -1).
        var opts = new XmlSerializerOptions { MaxDepth = 2 };
        using var depthParent = opts.CreateReader(new StringReader("<doc><root><tooDeep/></root></doc>"));
        Assert.True(depthParent.Read()); // <doc>
        Assert.True(depthParent.Read()); // <root> (Depth = 1)
        using var faultSub = depthParent.ReadSubtree();
        Assert.True(faultSub.Read()); // <root>
        Assert.Throws<XmlProcessingException>(() => faultSub.Read());
        Assert.Equal(CoreXmlReadState.Error, faultSub.ReadState);
        Assert.Equal(0, faultSub.Depth);
        Assert.False(faultSub.IsEmptyElement);
        Assert.False(faultSub.HasValue);
    }

    // #422 & #423: 1-byte chunked BOMs, Windows-1252 C1 bytes, and boundary invalid sequences preserve valid prefixes and exact fault position.
    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("utf-16le", true)]
    [InlineData("utf-16be", true)]
    [InlineData("utf-32le", true)]
    [InlineData("utf-32be", true)]
    public void One_byte_chunked_stream_reads_across_BOMs_and_windows1252_undefined_bytes(string codec, bool withBom)
    {
        Encoding encoding = codec switch
        {
            "utf-8" => new UTF8Encoding(withBom, true),
            "utf-16le" => new UnicodeEncoding(false, withBom, true),
            "utf-16be" => new UnicodeEncoding(true, withBom, true),
            "utf-32le" => new UTF32Encoding(false, withBom, true),
            "utf-32be" => new UTF32Encoding(true, withBom, true),
            _ => throw new ArgumentOutOfRangeException(nameof(codec))
        };
        string body = "Hello日本語😀";
        string xml = $"<?xml version='1.0' encoding='{codec}'?><r>{body}</r>";
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(xml)];

        using var stream = new ChunkedStream(bytes, chunk: 1);
        using var reader = new CandidateXmlReader(stream, allowLatin1AndWindows1252: true, bufferSize: 1, byteBufferSize: 4, historicalExperimentalSemantics: true);
        string? text = null;
        while (reader.Read())
            if (reader.NodeType == CoreXmlNodeType.Text) text = reader.Value;
        Assert.Equal(body, text);

        // Windows-1252 bytes 0x81, 0x8D, 0x8F, 0x90, 0x9D across buffer boundaries match System.Xml.XmlReader.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] winHdr = Encoding.ASCII.GetBytes("<?xml version='1.0' encoding='windows-1252'?><r>");
        byte[] winEnd = Encoding.ASCII.GetBytes("</r>");
        foreach (byte b in new byte[] { 0x81, 0x8D, 0x8F, 0x90, 0x9D })
        {
            byte[] winBytes = [.. winHdr, .. Enumerable.Repeat((byte)'a', 63), b, .. winEnd];
            using var nxr = XmlReader.Create(new MemoryStream(winBytes));
            string? expected = null;
            while (nxr.Read()) if (nxr.NodeType == XmlNodeType.Text) expected = nxr.Value;

            using var stx = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }.CreateReader(new ChunkedStream(winBytes, chunk: 1));
            string? actual = null;
            while (stx.Read()) if (stx.NodeType == CoreXmlNodeType.Text) actual = stx.Value;
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Utf8_surrogate_pair_at_staged_boundary_before_invalid_byte_preserves_prefix_and_exact_fault_column(bool asynchronous)
    {
        // When a 4-byte UTF-8 character (😀) lands at buffer.Length - written == 1 (staged into _characters[0..2])
        // and is immediately followed by an invalid UTF-8 byte (0xFF), TryReadBuffered must publish _characters[1]
        // (\uDE00) before throwing _decodingError.
        string body = new string('a', 53);
        string xml = $"<?xml version='1.0' encoding='utf-8'?><r><a>{body}</a>😀";
        byte[] bytes = [.. Encoding.UTF8.GetBytes(xml), 0xFF];
        int expectedCol = xml.Length + 1;

        using var reader = new CandidateXmlReader(new MemoryStream(bytes), bufferSize: 64, byteBufferSize: 4096, historicalExperimentalSemantics: true);
        string? seen = null;
        var err = asynchronous
            ? await Assert.ThrowsAsync<ParserFailure>(async () =>
            {
                while (await reader.ReadAsync())
                    if (reader.NodeType == CoreXmlNodeType.Text) seen = reader.Value;
            })
            : Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read())
                    if (reader.NodeType == CoreXmlNodeType.Text) seen = reader.Value;
            });

        Assert.Equal(body, seen);
        Assert.Equal(ParserErrorCode.InvalidEncoding, err.Code);
        Assert.Equal(1, err.Location.Line);
        Assert.Equal(expectedCol, err.Location.Column);
    }

    private static void DrainPublic(string xml, XmlSerializerOptions options, bool bytes)
    {
        using var reader = bytes
            ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            : options.CreateReader(new StringReader(xml));
        while (reader.Read()) { }
    }

    private sealed class ChunkedStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunk));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunk)]);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], cancellationToken);
    }
}
