using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class S2ReaderDtdRegressionTests
{
    [TestCase(false)]
    [TestCase(true)]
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
        var entityError = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DrainPublic(xml, entityOptions, bytes));
        entityError.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.EntityLimit);

        var docOptions = new XmlSerializerOptions
        {
            AllowDtd = true,
            MaxCharactersInDocument = xml.Length + 5_000,
            MaxCharactersFromEntities = 1_000_000
        };
        var docError = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DrainPublic(xml, docOptions, bytes));
        docError.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DocumentLimit);
    }

    [Test]
    public void Dtd_default_attributes_with_and_without_unresolved_references_enforce_public_guard()
    {
        // Normal defaults (ValueParts is null) succeed without allocating attribute value nodes during Read().
        string okXml = "<!DOCTYPE r [<!ATTLIST e a CDATA 'one' b CDATA 'two'>]><r><e/><e a='override'/></r>";
        var okOptions = new XmlSerializerOptions { AllowDtd = true };
        using (var reader = okOptions.CreateReader(new StringReader(okXml)))
        {
            reader.Read().ShouldBeTrue(); // DocumentType
            reader.Read().ShouldBeTrue(); // <r>
            reader.Read().ShouldBeTrue(); // <e/>
            reader.Name.ShouldBe("e");
            reader.AttributeCount.ShouldBe(2);
            reader.GetAttribute("a").ShouldBe("one");
            reader.GetAttribute("b").ShouldBe("two");
            reader.Read().ShouldBeTrue(); // <e a='override'/>
            reader.GetAttribute("a").ShouldBe("override");
            reader.GetAttribute("b").ShouldBe("two");
        }

        // Default with unresolved entity reference (ValueParts is not null) is still rejected by DepthLimitedXmlReader.
        string badXml = "<!DOCTYPE r [<!ENTITY % p ''>%p;<!ATTLIST e a CDATA '&missing;'>]><r><e/></r>";
        var badOptions = new XmlSerializerOptions { AllowDtd = true };
        using var badReader = badOptions.CreateReader(new StringReader(badXml));
        badReader.Read().ShouldBeTrue(); // DocumentType
        badReader.Read().ShouldBeTrue(); // <r>
        var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => badReader.Read());
        err.Message.ShouldStartWith("Unexpanded XML entity references cannot be consumed as complete values.",Shouldly.Case.Sensitive);
        badReader.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;</e>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''><!ENTITY outer '&empty;'>]><e>&outer;</e>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;<!--c--></e>","ElementValid")]
    [TestCase("<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY><!ENTITY empty ''>]><r><e>&empty;</e></r>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e></e>",null)]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e/>",null)]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY>]><e><!--c--></e>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY>]><e> </e>","ElementValid")]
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
                using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), chunk);
                result = options.ValidateInternalDtd(stream);
            }
            else
            {
                using var text = new BorrowedText(xml, chunk);
                result = options.ValidateInternalDtd(text);
            }

            result.Validity.ShouldBe(expectedRule is null ? XmlDtdValidity.Valid : XmlDtdValidity.Invalid);
            result.ReachedEndOfFile.ShouldBeTrue();
            result.IsComplete.ShouldBeTrue();
            result.Rule.ShouldBe(expectedRule);
            if (expectedRule is not null)
            {
                (result.LineNumber > 0).ShouldBeTrue();
                (result.LinePosition > 0).ShouldBeTrue();
            }
        }
    }

    // #419: Utf16ConformanceXmlReader.Value does not mutate _node.Attributes, and ReadValueChunk checks surrogates before CopyTo.
    [Test]
    public void Candidate_attribute_remains_immutable_after_partial_chunks_and_value_read()
    {
        using var reader = new Utf16ConformanceXmlReader(new StringReader("<r a='abcdef' b='1234'/>"), historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue();
        reader.MoveToAttribute("a").ShouldBeTrue();
        char[] buf = new char[2];
        reader.ReadValueChunk(buf, 0, 2).ShouldBe(2);
        new string(buf).ShouldBe("ab");
        reader.Value.ShouldBe("cdef");
        reader.Value.ShouldBe("cdef");
        reader.ReadValueChunk(buf, 0, 2).ShouldBe(2);
        new string(buf).ShouldBe("cd");
        reader.Value.ShouldBe("ef");

        // Backing attribute must remain intact across all navigation routes.
        reader.MoveToElement().ShouldBeTrue();
        reader.GetAttribute("a").ShouldBe("abcdef");
        reader.GetAttribute(0).ShouldBe("abcdef");
        reader.GetAttribute("a", "").ShouldBe("abcdef");
        reader.MoveToAttribute("a").ShouldBeTrue();
        reader.Value.ShouldBe("abcdef");
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.Value.ShouldBe("abcdef");
        reader.MoveToAttribute("b").ShouldBeTrue();
        reader.Value.ShouldBe("1234");
        reader.MoveToAttribute("a").ShouldBeTrue();
        reader.Value.ShouldBe("abcdef");
    }

    [Test]
    public void Candidate_read_value_chunk_does_not_clobber_buffer_on_surrogate_boundary_or_throw()
    {
        foreach (string xml in new[] { "<r>a😀</r>", "<r a='a😀'/>" })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue();
            if (xml.Contains("a='")) reader.MoveToAttribute("a").ShouldBeTrue();
            else reader.Read().ShouldBeTrue();

            char[] buf = ['#', '#', '#'];
            reader.ReadValueChunk(buf, 0, 2).ShouldBe(1);
            buf.ShouldBe(new[] { 'a', '#', '#' });

            char[] tiny = ['#'];
            var err = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.ReadValueChunk(tiny, 0, 1));
            err.Code.ShouldBe(ParserErrorCode.ValueChunkCapacity);
            tiny.ShouldBe(['#']);
        }
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task DepthLimitedXmlReader_faults_inner_reader_and_hides_rejected_node_state(bool bytes, bool asynchronous)
    {
        // 1. Unresolved entity reference in attribute
        {
            const string xml = "<!DOCTYPE r [<!ENTITY % p ''>%p;]><r a='hello &undeclared; world'/>";
            var options = new XmlSerializerOptions { AllowDtd = true };
            options.MakeReadOnly();
            using var inner = bytes
                ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: true)
                : new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true);
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            (asynchronous ? await guarded.ReadAsync() : guarded.Read()).ShouldBeTrue(); // DocumentType

            var err = asynchronous
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => guarded.Read());
            (err.LineNumber > 0).ShouldBeTrue();
            (err.LinePosition > 0).ShouldBeTrue();
            AssertFaultedState(guarded, inner, err.LineNumber, err.LinePosition);
        }

        // 2. MaxDepth exceeded
        {
            const string xml = "<r><child a='secret'/></r>";
            var options = new XmlSerializerOptions { MaxDepth = 1 };
            options.MakeReadOnly();
            using var inner = bytes
                ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                : new Utf16ConformanceXmlReader(new StringReader(xml));
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            (asynchronous ? await guarded.ReadAsync() : guarded.Read()).ShouldBeTrue(); // <r>

            var err = asynchronous
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => guarded.Read());
            err.LineNumber.ShouldBe(1);
            err.LinePosition.ShouldBe(4);
            AssertFaultedState(guarded, inner, 1, 4);
        }

        // 3. Reserved xmlns element prefix
        {
            const string xml = "<r><xmlns:x a='secret'/></r>";
            var options = new XmlSerializerOptions();
            options.MakeReadOnly();
            using var inner = bytes
                ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                : new Utf16ConformanceXmlReader(new StringReader(xml));
            using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
            (asynchronous ? await guarded.ReadAsync() : guarded.Read()).ShouldBeTrue(); // <r>

            var err = asynchronous
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await guarded.ReadAsync())
                : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => guarded.Read());
            (err.LineNumber > 0).ShouldBeTrue();
            (err.LinePosition > 0).ShouldBeTrue();
            AssertFaultedState(guarded, inner, err.LineNumber, err.LinePosition);
        }

        static void AssertFaultedState(DepthLimitedXmlReader guarded, Utf16ConformanceXmlReader inner, int line, int pos)
        {
            guarded.ReadState.ShouldBe(CoreXmlReadState.Error);
            inner.ReadState.ShouldBe(CoreXmlReadState.Error);
            guarded.NodeType.ShouldBe(CoreXmlNodeType.None);
            inner.NodeType.ShouldBe(CoreXmlNodeType.None);
            guarded.Name.ShouldBe("");
            inner.Value.ShouldBe("");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => _=guarded.Value);
            guarded.AttributeCount.ShouldBe(0);
            guarded.GetAttribute("a").ShouldBeNull();
            guarded.LookupNamespace("x").ShouldBeNull();
            guarded.MoveToFirstAttribute().ShouldBeFalse();
            guarded.MoveToElement().ShouldBeFalse();
            guarded.ReadAttributeValue().ShouldBeFalse();
            guarded.HasLineInfo().ShouldBeTrue();
            guarded.LineNumber.ShouldBe(line);
            guarded.LinePosition.ShouldBe(pos);
            guarded.Close();
            guarded.ReadState.ShouldBe(CoreXmlReadState.Closed);
            guarded.HasLineInfo().ShouldBeFalse();
            guarded.LineNumber.ShouldBe(0);
            guarded.LinePosition.ShouldBe(0);
        }
    }
    [TestCase("<doc xmlns:p='urn:p'><p:sub/></doc>")]
    [TestCase("<doc xmlns:p='urn:p'><p:sub a='1'/></doc>")]
    public void SubtreeReader_synthetic_xmlns_and_boundary_states_do_not_leak_parent(string xml)
    {
        using var owned = new XmlSerializerOptions().CreateReader(new StringReader(xml));
        owned.Read().ShouldBeTrue(); // <doc>
        owned.Read().ShouldBeTrue(); // <p:sub>

        using (var subOwned = owned.ReadSubtree())
        {
            // Initial state
            subOwned.Depth.ShouldBe(0);
            subOwned.IsEmptyElement.ShouldBeFalse();
            subOwned.HasValue.ShouldBeFalse();
            subOwned.IsDefault.ShouldBeFalse();
            subOwned.QuoteChar.ShouldBe('"');

            // Root element of subtree
            subOwned.Read().ShouldBeTrue();
            subOwned.Depth.ShouldBe(0);
            subOwned.IsEmptyElement.ShouldBeTrue();
            subOwned.HasValue.ShouldBeFalse();

            // Synthetic xmlns:p attribute
            subOwned.MoveToAttribute("xmlns:p").ShouldBeTrue();
            subOwned.Depth.ShouldBe(1);
            subOwned.HasValue.ShouldBeTrue();
            subOwned.IsEmptyElement.ShouldBeFalse();
            subOwned.IsDefault.ShouldBeFalse();
            subOwned.QuoteChar.ShouldBe('"');

            // ReadValueChunk on synthetic attribute, then ReadAttributeValue resets _nsIncReadOffset
            char[] ownedBuf = new char[5];
            subOwned.ReadValueChunk(ownedBuf, 0, 5).ShouldBe(5);
            new string(ownedBuf).ShouldBe("urn:p");

            subOwned.ReadAttributeValue().ShouldBeTrue();
            subOwned.NodeType.ShouldBe(CoreXmlNodeType.Text);
            subOwned.Depth.ShouldBe(2);
            subOwned.HasValue.ShouldBeTrue();
            subOwned.IsEmptyElement.ShouldBeFalse();
            subOwned.IsDefault.ShouldBeFalse();
            subOwned.QuoteChar.ShouldBe('"');

            Array.Clear(ownedBuf);
            subOwned.ReadValueChunk(ownedBuf, 0, 5).ShouldBe(5);
            new string(ownedBuf).ShouldBe("urn:p");

            // MoveToFirstAttribute when native attribute exists must not leak synthetic Depth
            if (xml.Contains("a='1'"))
            {
                subOwned.MoveToFirstAttribute().ShouldBeTrue();
                subOwned.Name.ShouldBe("a");
                subOwned.Depth.ShouldBe(1);
                subOwned.HasValue.ShouldBeTrue();
                subOwned.IsEmptyElement.ShouldBeFalse();
                subOwned.QuoteChar.ShouldBe('\'');
            }

            // EndOfFile & Closed never produce negative Depth even after parent advances
            subOwned.Read().ShouldBeFalse();
            subOwned.Depth.ShouldBe(0);
            subOwned.IsEmptyElement.ShouldBeFalse();
            subOwned.HasValue.ShouldBeFalse();

            subOwned.Close();
            subOwned.Depth.ShouldBe(0);

            owned.Read().ShouldBeTrue(); // </doc> at depth 0 (< _initialDepth=1)
            subOwned.Depth.ShouldBe(0);
            owned.Read().ShouldBeFalse(); // EOF at depth 0
            subOwned.Depth.ShouldBe(0);
        }

        // State.Error also reports Depth == 0 and IsEmptyElement == false
        using var errParent = new XmlSerializerOptions().CreateReader(new StringReader("<doc><sub/></doc>"));
        errParent.Read().ShouldBeTrue(); // <doc>
        errParent.Read().ShouldBeTrue(); // <sub/>
        using var errSub = errParent.ReadSubtree();
        errSub.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => errSub.ReadContentAsInt());
        errSub.ReadState.ShouldBe(CoreXmlReadState.Error);
        errSub.Depth.ShouldBe(0);
        errSub.IsEmptyElement.ShouldBeFalse();
        errSub.HasValue.ShouldBeFalse();
    }
    [TestCase("utf-8","windows-1252")]
    [TestCase("utf-8","cp1252")]
    [TestCase("utf-16le","windows-1252")]
    [TestCase("utf-16be","cp1252")]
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
        var publicErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (publicReader.Read()) { } });
        publicErr.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.InvalidEncoding);

        // Direct Utf16ConformanceXmlReader (both strictUtf8Utf16 = true and false)
        foreach (bool strict in new[] { true, false })
        {
            using var candidate = new Utf16ConformanceXmlReader(new MemoryStream(payload), strictUtf8Utf16: strict, allowLatin1AndWindows1252: false, historicalExperimentalSemantics: !strict);
            var err = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (candidate.Read()) { } });
            err.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
        }
    }
    [TestCase("windows-1252")]
    [TestCase("cp1252")]
    public void Windows1252_without_bom_reports_UnsupportedEncoding_when_disabled(string declared)
    {
        byte[] payload = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{declared}'?><a/>");
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = false };
        using var publicReader = options.CreateReader(new MemoryStream(payload));
        var publicErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (publicReader.Read()) { } });
        publicErr.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.UnsupportedEncoding);
    }
    [TestCase("utf-8",1)]
    [TestCase("utf-8",3)]
    [TestCase("utf-8",4096)]
    [TestCase("utf-16le",1)]
    [TestCase("utf-16le",3)]
    [TestCase("utf-16le",4096)]
    [TestCase("utf-16be",1)]
    [TestCase("utf-16be",3)]
    [TestCase("utf-16be",4096)]
    [TestCase("utf-32le",3)]
    [TestCase("utf-32be",3)]
    [TestCase("iso-8859-1",7)]
    [TestCase("windows-1252",7)]
    [TestCase("us-ascii",7)]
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
            using var reader = new Utf16ConformanceXmlReader(stream, allowLatin1AndWindows1252: true, bufferSize: bufferSize, historicalExperimentalSemantics: true);
            string? text = null;
            while (asynchronous ? await reader.ReadAsync() : reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Text) text = reader.Value;
            }
            text.ShouldBe(body);
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }
    [TestCase("utf-8","FF")]
    [TestCase("us-ascii","80")]
    [TestCase("utf-16le","00D84100")]
    [TestCase("utf-16be","D8000041")]
    [TestCase("utf-16le","00DC")]
    [TestCase("utf-32le","00001100")]
    [TestCase("utf-32be","00110000")]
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
            using var reader = new Utf16ConformanceXmlReader(new MemoryStream(bytes), allowLatin1AndWindows1252: true, bufferSize: bufferSize, historicalExperimentalSemantics: true);
            var err = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            err.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            err.InnerException.ShouldBeOfType<DecoderFallbackException>();
            err.Location.Line.ShouldBe(1);
            err.Location.Column.ShouldBe(header.Length + prefixText.Length + 1);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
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
            ? await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { while (await reader.ReadAsync()) { } })
            : ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
        err.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.EntityLimit);
    }
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY empty ''>]><e>&empty;&empty;</e>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ELEMENT a EMPTY><!ENTITY empty ''>]><e><a>&empty;</a></e>","ElementValid")]
    [TestCase("<!DOCTYPE e [<!ELEMENT e EMPTY><!ENTITY % p ''>%p;<!ENTITY empty ''>]><e>&empty;</e>","ElementValid")]
    public void Empty_element_nested_and_repeated_empty_entities_fail_element_valid(string xml, string expectedRule)
    {
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(new StringReader(xml));
        result.Validity.ShouldBe(XmlDtdValidity.Invalid);
        result.Rule.ShouldBe(expectedRule);
    }

    // #419: Entity-bearing attributes remain immutable after partial ReadValueChunk -> Value -> navigation.
    [Test]
    public void Candidate_entity_bearing_attributes_remain_immutable_after_partial_chunks_and_value()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY % p ''>%p;<!ENTITY e 'cd'>]><r a='ab&e;ef' b='ab&missing;ef'/>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true, eventObservation: true);
        while (reader.Read() && reader.NodeType != CoreXmlNodeType.Element) { }

        // Expanded entity attribute 'a'
        reader.MoveToAttribute("a").ShouldBeTrue();
        char[] buf = new char[2];
        reader.ReadValueChunk(buf, 0, 2).ShouldBe(2);
        new string(buf).ShouldBe("ab");
        reader.Value.ShouldBe("cdef");
        reader.MoveToElement().ShouldBeTrue();
        reader.GetAttribute("a").ShouldBe("abcdef");
        reader.MoveToAttribute("a").ShouldBeTrue();
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.Value.ShouldBe("abcdef");

        // Unresolved entity attribute 'b'
        reader.MoveToAttribute("b").ShouldBeTrue();
        reader.ReadAttributeValue().ShouldBeTrue(); // "ab"
        char[] one = new char[1];
        reader.ReadValueChunk(one, 0, 1).ShouldBe(1);
        one[0].ShouldBe('a');
        reader.Value.ShouldBe("b");
        reader.ReadAttributeValue().ShouldBeTrue(); // EntityReference("missing")
        reader.NodeType.ShouldBe(CoreXmlNodeType.EntityReference);
        reader.ReadAttributeValue().ShouldBeTrue(); // "ef"
        reader.ReadValueChunk(one, 0, 1).ShouldBe(1);
        one[0].ShouldBe('e');
        reader.Value.ShouldBe("f");
        reader.MoveToAttribute("b").ShouldBeTrue();
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.Value.ShouldBe("ab");
    }

    // #420: DepthLimitedXmlReader refuses/hides all rejected values after guard failures and preserves location on ReadAsync/Read.
    [Test]
    public async Task DepthLimitedXmlReader_post_fault_refuses_read_async_and_hides_default_namespace()
    {
        const string xml = "<r xmlns='urn:default' xmlns:x='urn:x'><child secret='1'/></r>";
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        options.MakeReadOnly();
        using var inner = new Utf16ConformanceXmlReader(new StringReader(xml));
        using var guarded = new DepthLimitedXmlReader(inner, options, normalizeParserFailures: true);
        (await guarded.ReadAsync()).ShouldBeTrue(); // <r>
        var err = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await guarded.ReadAsync());
        err.LineNumber.ShouldBe(1);
        err.LinePosition.ShouldBe(40);
        guarded.ReadState.ShouldBe(CoreXmlReadState.Error);
        guarded.Read().ShouldBeFalse();
        (await guarded.ReadAsync()).ShouldBeFalse();
        guarded.LookupNamespace("").ShouldBe("");
        guarded.LookupNamespace("x").ShouldBeNull();
        guarded.GetAttribute("secret").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => guarded.GetAttribute(0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => guarded.MoveToAttribute(0));
        guarded.MoveToNextAttribute().ShouldBeFalse();
        guarded.LineNumber.ShouldBe(1);
        guarded.LinePosition.ShouldBe(40);
    }

    // #421: CoreXmlSubtreeReader differential parity against System.Xml.XmlReader and Error-state Depth invariant.
    [Test]
    public void SubtreeReader_matches_native_MoveToFirstAttribute_and_never_returns_negative_depth_on_parent_fault()
    {
        const string xml = "<doc xmlns:p='urn:p'><p:sub a='1' b='2'/></doc>";
        using var nativeParent = XmlReader.Create(new StringReader(xml));
        nativeParent.Read().ShouldBeTrue();
        nativeParent.Read().ShouldBeTrue();
        using var nativeSub = nativeParent.ReadSubtree();
        nativeSub.Read().ShouldBeTrue();
        nativeSub.MoveToAttribute("xmlns:p").ShouldBeTrue();
        nativeSub.MoveToFirstAttribute().ShouldBeTrue();
        nativeSub.Name.ShouldBe("a");
        nativeSub.MoveToNextAttribute().ShouldBeFalse();

        using var stxParent = new XmlSerializerOptions().CreateReader(new StringReader(xml));
        stxParent.Read().ShouldBeTrue();
        stxParent.Read().ShouldBeTrue();
        using var stxSub = stxParent.ReadSubtree();
        stxSub.Read().ShouldBeTrue();
        stxSub.MoveToAttribute("xmlns:p").ShouldBeTrue();
        stxSub.MoveToFirstAttribute().ShouldBeTrue();
        stxSub.Name.ShouldBe("a");
        stxSub.MoveToNextAttribute().ShouldBeFalse();

        // When parent DepthLimitedXmlReader faults during subtree Read(), ReadState is Error and Depth must be 0 (never -1).
        var opts = new XmlSerializerOptions { MaxDepth = 2 };
        using var depthParent = opts.CreateReader(new StringReader("<doc><root><tooDeep/></root></doc>"));
        depthParent.Read().ShouldBeTrue(); // <doc>
        depthParent.Read().ShouldBeTrue(); // <root> (Depth = 1)
        using var faultSub = depthParent.ReadSubtree();
        faultSub.Read().ShouldBeTrue(); // <root>
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => faultSub.Read());
        faultSub.ReadState.ShouldBe(CoreXmlReadState.Error);
        faultSub.Depth.ShouldBe(0);
        faultSub.IsEmptyElement.ShouldBeFalse();
        faultSub.HasValue.ShouldBeFalse();
    }
    [TestCase("utf-8",true)]
    [TestCase("utf-16le",true)]
    [TestCase("utf-16be",true)]
    [TestCase("utf-32le",true)]
    [TestCase("utf-32be",true)]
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
        using var reader = new Utf16ConformanceXmlReader(stream, allowLatin1AndWindows1252: true, bufferSize: 1, byteBufferSize: 4, historicalExperimentalSemantics: true);
        string? text = null;
        while (reader.Read())
            if (reader.NodeType == CoreXmlNodeType.Text) text = reader.Value;
        text.ShouldBe(body);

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
            actual.ShouldBe(expected);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Utf8_surrogate_pair_at_staged_boundary_before_invalid_byte_preserves_prefix_and_exact_fault_column(bool asynchronous)
    {
        // When a 4-byte UTF-8 character (😀) lands at buffer.Length - written == 1 (staged into _characters[0..2])
        // and is immediately followed by an invalid UTF-8 byte (0xFF), TryReadBuffered must publish _characters[1]
        // (\uDE00) before throwing _decodingError.
        string body = new string('a', 53);
        string xml = $"<?xml version='1.0' encoding='utf-8'?><r><a>{body}</a>😀";
        byte[] bytes = [.. Encoding.UTF8.GetBytes(xml), 0xFF];
        int expectedCol = xml.Length + 1;

        using var reader = new Utf16ConformanceXmlReader(new MemoryStream(bytes), bufferSize: 64, byteBufferSize: 4096, historicalExperimentalSemantics: true);
        string? seen = null;
        var err = asynchronous
            ? await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () =>
            {
                while (await reader.ReadAsync())
                    if (reader.NodeType == CoreXmlNodeType.Text) seen = reader.Value;
            })
            : ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read())
                    if (reader.NodeType == CoreXmlNodeType.Text) seen = reader.Value;
            });

        seen.ShouldBe(body);
        err.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
        err.Location.Line.ShouldBe(1);
        err.Location.Column.ShouldBe(expectedCol);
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
