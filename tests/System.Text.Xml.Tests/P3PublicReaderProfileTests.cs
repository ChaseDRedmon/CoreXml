using System.Text;
using System.Text.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using S = System.Text.Xml.XmlSerializer;
using Failure = System.Text.Xml.Internal.Reader.ParserFailure;
using Code = System.Text.Xml.Internal.Reader.ParserErrorCode;

namespace SystemTextXml.Tests;

// Ordinary finite inputs only. These are authored expectations, not executed gate evidence.
public sealed class P3PublicReaderProfileTests
{
    public static TheoryData<string, bool, string?> PublicEncodings => new()
    {
        { "utf8", false, null }, { "utf8", true, null },
        { "utf8", false, "utf-8" }, { "utf8", true, "uTf-8" },
        { "le", true, null }, { "be", true, null },
        { "le", true, "utf-16" }, { "be", true, "UTF-16" },
        { "le", false, "utf-16le" }, { "be", false, "utf-16be" },
        { "le", true, "utf-16le" }, { "be", true, "utf-16be" }
    };

    [Theory]
    [MemberData(nameof(PublicEncodings))]
    public void Default_byte_factories_and_serializer_entries_accept_the_specified_profile(string order, bool bom, string? declaration)
    {
        byte[] wire = Wire(order, bom, declaration, "<String>éΩ😀</String>");
        foreach (int chunk in new[] { 1, 2, 31 })
        {
            using var input = new ShortInput(wire, chunk);
            var options = new XmlSerializerOptions();
            using (var reader = options.CreateReader(input))
            {
                Assert.IsType<DepthLimitedXmlReader>(reader);
                Assert.True(options.IsReadOnly);
                Assert.NotNull(reader.Settings); // Candidate provenance, not a native comparison.
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("éΩ😀", reader.ReadElementContentAsString());
                Assert.False(reader.Read());
            }
            AssertOpen(input);
            foreach (int route in new[] { 0, 1, 2 })
            {
                using var source = new ShortInput(wire, chunk);
                string? value = route switch
                {
                    0 => S.Deserialize<string>(source),
                    1 => (string?)S.Deserialize(source, typeof(string)),
                    _ => S.Deserialize<string>(source, new TestContext())
                };
                Assert.Equal("éΩ😀", value);
                AssertOpen(source);
            }
        }
        Assert.Equal("éΩ😀", S.Deserialize<string>(wire.AsSpan()));
        using var privateInput = new ShortInput(wire, 1);
        using (var privateReader = new XmlSerializerOptions().CreateCandidateReader(privateInput))
            Assert.Equal("éΩ😀", S.Deserialize<string>(privateReader));
        AssertOpen(privateInput);
    }

    [Theory]
    [MemberData(nameof(PublicEncodings))]
    public async Task Actual_public_async_scalar_and_list_select_the_default_candidate_without_sync_IO(string order, bool bom, string? declaration)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(Wire(order, bom, declaration, "<String>éΩ😀</String>"), 1, asyncOnly: true);
        Assert.Equal("éΩ😀", await S.DeserializeAsync<string>(scalar, cancellationToken: deadline.Token));
        Assert.True(scalar.AsyncReads > 0);
        AssertOpen(scalar);
        using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>éΩ😀</Item><Item>next</Item></List>"), 2, asyncOnly: true);
        var values = new List<string?>();
        await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, cancellationToken: deadline.Token)) values.Add(value);
        Assert.Equal(new[] { "éΩ😀", "next" }, values, StringComparer.Ordinal);
        Assert.True(list.AsyncReads > 0);
        AssertOpen(list);
    }

    [Theory]
    [InlineData("latin1", "iso-8859-1", "é")]
    [InlineData("latin1", "latin1", "é")]
    [InlineData("utf8", "us-ascii", "plain")]
    [InlineData("utf8", "unicode-1-1-utf-8", "é")]
    [InlineData("le", "unicode", "é")]
    [InlineData("be", "unicodeFFFE", "é")]
    [InlineData("utf32le", "utf-32", "é")]
    [InlineData("utf32be", "utf-32", "é")]
    public async Task Public_profile_exclusions_do_not_narrow_the_private_finite_reader(string order, string declaration, string value)
    {
        bool bom = order is "le" or "be" or "utf32le" or "utf32be";
        byte[] wire = Wire(order, bom, declaration, "<String>" + value + "</String>");
        using var input = new ShortInput(wire, 1);
        var error = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlSerializerOptions().CreateReader(input);
            while (reader.Read()) { }
        });
        AssertPublicFailure(error, Code.UnsupportedEncoding);
        AssertOpen(input);
        using var privateInput = new ShortInput(wire, 1);
        using (var reader = new XmlSerializerOptions().CreateCandidateReader(privateInput))
        {
            reader.MoveToContent();
            Assert.Equal(value, reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }
        AssertOpen(privateInput);
        using var privateText = new StringReader(Declaration(declaration) + "<String>" + value + "</String>");
        using (var textReader = new XmlSerializerOptions().CreateCandidateReader(privateText))
            Assert.Equal(value, S.Deserialize<string>(textReader));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(wire, 1, asyncOnly: true);
        AssertPublicFailure(await Assert.ThrowsAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(scalar, cancellationToken: deadline.Token); }), Code.UnsupportedEncoding);
        AssertOpen(scalar);
        using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>" + value + "</Item></List>"), 1, asyncOnly: true);
        AssertPublicFailure(await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            await foreach (var ignored in S.DeserializeAsyncEnumerable<string>(list, cancellationToken: deadline.Token)) { }
        }), Code.UnsupportedEncoding);
        AssertOpen(list);
    }

    public static IEnumerable<object[]> PrivateOnlyEncodings()
    {
        foreach (string name in new[] { "iso-ir-100", "iso8859-1", "iso-8859-1", "iso_8859-1", "latin1", "l1", "ibm819", "cp819", "csisolatin1" })
            yield return new object[] { "latin1", false, name, "é" };
        foreach (string name in new[] { "ansi_x3.4-1968", "ansi_x3.4-1986", "cp367", "csascii", "ibm367", "iso-ir-6", "iso646-us", "us", "us-ascii", "ascii" })
            yield return new object[] { "utf8", false, name, "plain" };
        foreach (string name in new[] { "unicode-1-1-utf-8", "unicode-2-0-utf-8", "x-unicode-1-1-utf-8", "x-unicode-2-0-utf-8" })
            yield return new object[] { "utf8", false, name, "éΩ" };
        foreach (string order in new[] { "le", "be" })
        foreach (string name in new[] { "ucs-2", "iso-10646-ucs-2" })
            yield return new object[] { order, true, name, "éΩ" };
        yield return new object[] { "le", true, "unicode", "éΩ" };
        yield return new object[] { "be", true, "unicodefffe", "éΩ" };
        foreach (string order in new[] { "utf32le", "utf32be" })
        foreach (string name in new[] { "utf-32", "ucs-4", "iso-10646-ucs-4", string.Equals(order, "utf32le", StringComparison.Ordinal) ? "utf-32le" : "utf-32be" })
            yield return new object[] { order, true, name, "éΩ" };
    }

    [Theory]
    [MemberData(nameof(PrivateOnlyEncodings))]
    public void Full_private_encoding_allowlist_is_a_separate_control_not_a_public_decoder_fallback(string order, bool bom, string declaration, string value)
    {
        byte[] wire = Wire(order, bom, declaration, "<String>" + value + "</String>");
        using var input = new ShortInput(wire, 1);
        using (var privateReader = new XmlSerializerOptions().CreateCandidateReader(input))
            Assert.Equal(value, S.Deserialize<string>(privateReader));
        AssertOpen(input);
        using var excluded = new ShortInput(wire, 1);
        AssertPublicFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(excluded)), Code.UnsupportedEncoding);
        AssertOpen(excluded);
    }

    [Theory]
    [InlineData("le", false, "utf-16")]
    [InlineData("be", false, "utf-16")]
    [InlineData("le", true, "utf-16be")]
    [InlineData("be", true, "utf-16le")]
    [InlineData("utf8", true, "utf-16")]
    public void Public_spec_declarations_require_the_matching_signature_and_generic_UTF16_mark(string order, bool bom, string declaration)
    {
        using var input = new ShortInput(Wire(order, bom, declaration, "<String>value</String>"), 1);
        AssertPublicFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(input)), Code.InvalidEncoding);
        AssertOpen(input);
    }

    public static TheoryData<string, bool, string, bool> DeclarationPrecedence => new()
    {
        // Recognized contradictions win over the smaller public declaration allowlist.
        { "utf8", true, "iso-8859-1", true }, // Original hst-lhs-007 family.
        { "utf8", true, "ASCII", true },
        { "utf8", true, "unicode", true },
        { "utf8", true, "ucs-2", true },
        { "utf8", true, "utf-32", true },
        { "le", true, "latin1", true },
        { "be", true, "us-ascii", true },
        { "le", true, "unicodeFFFE", true },
        { "be", true, "unicode", true },
        { "le", true, "ucs-4", true },
        { "be", true, "utf-32le", true },
        { "le", false, "iso-8859-1", true },
        { "be", false, "ascii", true },
        { "le", false, "unicodefffe", true },
        { "be", false, "unicode-1-1-utf-8", true },
        { "be", false, "iso-10646-ucs-4", true },
        // Matching aliases remain excluded: classification must not widen the decoder profile.
        { "utf8", true, "unicode-1-1-utf-8", false },
        { "le", true, "unicode", false },
        { "be", true, "unicodeFFFE", false },
        { "le", false, "ucs-2", false },
        { "be", false, "iso-10646-ucs-2", false },
        // Unknown and overbound but grammatically valid EncNames cannot prove a conflict.
        { "utf8", true, "x-ordinary-codec", false },
        { "be", true, "x-ordinary-codec", false },
        { "le", false, "x-ordinary-codec-name", false }, // 21 characters; folding bound is 19.
        // Default BOMless UTF-8 alone is not an authoritative signature.
        { "utf8", false, "iso-8859-1", false },
        { "utf8", false, "ascii", false },
        { "utf8", false, "unicodefffe", false },
        { "utf8", false, "ucs-2", false },
        { "utf8", false, "utf-32", false }
    };

    [Theory]
    [MemberData(nameof(DeclarationPrecedence))]
    public async Task Public_declaration_precedence_is_shared_by_actual_sync_and_async_entries(
        string order, bool bom, string declaration, bool conflict)
    {
        Code expected = conflict ? Code.InvalidEncoding : Code.UnsupportedEncoding;
        void Check(XmlProcessingException error)
        {
            var cause = AssertPublicFailure(error, expected);
            Assert.Equal(1, cause.LineNumber);
            Assert.Equal(Declaration(declaration).Length + 1, cause.LinePosition);
            if (!conflict)
                Assert.Equal("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.", cause.RawMessage);
        }
        byte[] wire = Wire(order, bom, declaration, "<String>éΩ😀</String>");
        foreach (var options in new[] { XmlSerializerOptions.Default, new XmlSerializerOptions
            { MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024, MaxDepth = 16 } })
        {
            Assert.Equal(Xml10Edition.Fifth, options.XmlEdition);
            foreach (int chunk in new[] { 1, 31 })
            {
                using var factory = new ShortInput(wire, chunk);
                Check(Assert.Throws<XmlProcessingException>(() =>
                {
                    using var reader = options.CreateReader(factory);
                    while (reader.Read()) { }
                }));
                AssertOpen(factory);
                using var sync = new ShortInput(wire, chunk);
                Check(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(sync, options)));
                AssertOpen(sync);
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var scalar = new ShortInput(wire, 1, asyncOnly: true);
            Check(await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                { await S.DeserializeAsync<string>(scalar, options, deadline.Token); }));
            Assert.True(scalar.AsyncReads > 0);
            AssertOpen(scalar);
            using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>éΩ😀</Item></List>"), 1, asyncOnly: true);
            var values = new List<string?>();
            Check(await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, options, deadline.Token)) values.Add(value);
            }));
            Assert.Empty(values);
            Assert.True(list.AsyncReads > 0);
            AssertOpen(list);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_native_selection_preserves_declared_latin1_for_actual_scalar_and_list(bool native)
    {
        // Retired native selector: true now selects owned Fourth, false Fifth; row identity remains.
        var edition = native ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        var options = new XmlSerializerOptions { XmlEdition = edition };
        byte[] scalarWire = Wire("latin1", false, "iso-8859-1", "<String>é</String>");
        byte[] listWire = Wire("latin1", false, "iso-8859-1", "<List><Item>é</Item></List>");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(scalarWire, 1, asyncOnly: true);
        var scalarCause = AssertPublicFailure(await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            { await S.DeserializeAsync<string>(scalar, options, deadline.Token); }), Code.UnsupportedEncoding);
        Assert.Equal("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.", scalarCause.RawMessage);
        Assert.True(options.IsReadOnly); Assert.Equal(edition, options.XmlEdition);
        Assert.Throws<InvalidOperationException>(() => options.XmlEdition = native ? Xml10Edition.Fifth : Xml10Edition.Fourth);
        Assert.True(scalar.AsyncReads > 0); Assert.Equal(0, scalar.Reads);
        AssertOpen(scalar);
        using var list = new ShortInput(listWire, 1, asyncOnly: true);
        var values = new List<string?>();
        async Task ReadList()
        {
            await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, options, deadline.Token)) values.Add(value);
        }
        var listCause = AssertPublicFailure(await Assert.ThrowsAsync<XmlProcessingException>(ReadList), Code.UnsupportedEncoding);
        Assert.Equal("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.", listCause.RawMessage);
        Assert.Empty(values);
        Assert.True(list.AsyncReads > 0); Assert.Equal(0, list.Reads);
        AssertOpen(list);
        if (native)
        {
            // Separate nonshipping decoder positives, never native async or serializer binding.
            using var historicalScalar = new ShortInput(scalarWire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalScalar, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("String", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                Assert.Equal("é", reader.ReadElementContentAsString());
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            AssertOpen(historicalScalar);
            using var historicalList = new ShortInput(listWire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalList, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("List", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                reader.ReadStartElement();
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("Item", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                Assert.Equal("é", reader.ReadElementContentAsString());
                Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
                Assert.Equal("List", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                reader.ReadEndElement(); Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            AssertOpen(historicalList);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task Ordinary_async_cancellation_settles_and_leaves_scalar_and_list_inputs_borrowed(bool native, bool list)
    {
        foreach (bool beforeRead in new[] { true, false })
        {
            using var cancellation = new CancellationTokenSource();
            using var input = new ShortInput(Encoding.UTF8.GetBytes(list ? "<List><Item>value</Item></List>" : "<String>value</String>"), 1, asyncOnly: true)
            { CancelOnSecondRead = beforeRead ? null : cancellation };
            if (beforeRead) cancellation.Cancel();
            // Retired native argument retains its rows as owned Fourth/Fifth selection.
            var options = new XmlSerializerOptions { XmlEdition = native ? Xml10Edition.Fourth : Xml10Edition.Fifth };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                if (list)
                    await foreach (var ignored in S.DeserializeAsyncEnumerable<string>(input, options, cancellation.Token)) { }
                else await S.DeserializeAsync<string>(input, options, cancellation.Token);
            });
            Assert.Equal(0, input.ActiveReads);
            if (beforeRead) Assert.Equal(0, input.AsyncReads);
            else { Assert.Equal(2, input.AsyncReads); Assert.True(input.LastToken.IsCancellationRequested); }
            AssertOpen(input);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public void Public_PI_fragments_have_literal_Fifth_Edition_targets_and_advance_to_the_next_sibling(bool bytes, bool outer)
    {
        foreach (string target in new[] { "probe", "\u037f", "\U00010000" })
        foreach (string data in new[] { "", "data" })
        {
            string pi = "<?" + target + (data.Length == 0 ? "" : " " + data) + "?>";
            string xml = "<doc><r>" + pi + "</r><next/></doc>";
            using var text = new TrackingTextReader(xml);
            using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            var options = new XmlSerializerOptions();
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.True(reader.Read()); Assert.True(reader.Read());
            Assert.Equal("r", reader.Name);
            string expected = "<?" + target + " " + data + "?>";
            Assert.Equal(outer ? "<r>" + expected + "</r>" : expected, outer ? reader.ReadOuterXml() : reader.ReadInnerXml());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("next", reader.Name);
            Assert.True(reader.IsEmptyElement);
            while (reader.Read()) { }
            Assert.True(reader.EOF);
            reader.Close();
            if (bytes) AssertOpen(stream); else AssertOpen(text);
        }
    }

    [Theory]
    [InlineData(false, false, false)] [InlineData(true, false, false)]
    [InlineData(false, true, false)] [InlineData(true, true, false)]
    [InlineData(false, false, true)] [InlineData(true, false, true)]
    [InlineData(false, true, true)] [InlineData(true, true, true)]
    public async Task Ordinary_mixed_fragments_match_literal_and_separately_positioned_native_cursor(bool bytes, bool outer, bool awaited)
    {
        const string xml = "<doc xmlns:p=\"urn:p\"><p:r a=\"A&amp;&quot;\">x&lt;y<![CDATA[z]]><!--m--><?probe data?><empty/></p:r><after/></doc>";
        const string inner = "x&lt;y<![CDATA[z]]><!--m--><?probe data?><empty />";
        string expected = outer ? "<p:r a=\"A&amp;&quot;\" xmlns:p=\"urn:p\">" + inner + "</p:r>" : inner;
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        using var nativeInput = new TrackingTextReader(xml);
        using var native = System.Xml.XmlReader.Create(nativeInput, new System.Xml.XmlReaderSettings { Async = true, CloseInput = false });
        if (awaited)
        {
            Assert.True(await reader.ReadAsync()); Assert.True(await reader.ReadAsync());
            Assert.True(await native.ReadAsync()); Assert.True(await native.ReadAsync());
        }
        else
        {
            Assert.True(reader.Read()); Assert.True(reader.Read());
            Assert.True(native.Read()); Assert.True(native.Read());
        }
        Assert.Equal((CoreXmlNodeType.Element, "p:r", "urn:p", 1), (reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth));
        Assert.Equal((System.Xml.XmlNodeType.Element, "p:r", "urn:p", 1), (native.NodeType, native.Name, native.NamespaceURI, native.Depth));
        string actual = awaited
            ? await (outer ? reader.ReadOuterXmlAsync() : reader.ReadInnerXmlAsync())
            : outer ? reader.ReadOuterXml() : reader.ReadInnerXml();
        string comparison = awaited
            ? await (outer ? native.ReadOuterXmlAsync() : native.ReadInnerXmlAsync())
            : outer ? native.ReadOuterXml() : native.ReadInnerXml();
        Assert.Equal(expected, actual);
        Assert.Equal(expected, comparison);
        Assert.Equal(comparison, actual);
        Assert.Equal((CoreXmlNodeType.Element, "after", "", 1, true, CoreXmlReadState.Interactive),
            (reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth, reader.IsEmptyElement, reader.ReadState));
        Assert.Equal((System.Xml.XmlNodeType.Element, "after", "", 1, true, System.Xml.ReadState.Interactive),
            (native.NodeType, native.Name, native.NamespaceURI, native.Depth, native.IsEmptyElement, native.ReadState));
        reader.Close(); native.Close();
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        Assert.Equal(0, nativeInput.Disposals);
        _ = nativeInput.Peek();
    }

    [Theory]
    [InlineData(false, "A&amp;\"")]
    [InlineData(true, "a=\"A&amp;&quot;\"")]
    public void Ordinary_attribute_fragments_escape_the_same_attribute_and_restore_its_cursor(bool outer, string expected)
    {
        const string xml = "<r a=\"A&amp;&quot;\"/>";
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new TrackingTextReader(xml);
            using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
            using var nativeInput = new TrackingTextReader(xml);
            using var native = System.Xml.XmlReader.Create(nativeInput);
            Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
            Assert.True(native.Read()); Assert.True(native.MoveToAttribute("a"));
            string actual = outer ? reader.ReadOuterXml() : reader.ReadInnerXml();
            string comparison = outer ? native.ReadOuterXml() : native.ReadInnerXml();
            Assert.Equal(expected, actual);
            Assert.Equal(expected, comparison);
            Assert.Equal((CoreXmlNodeType.Attribute, "a", "A&\"", 1, CoreXmlReadState.Interactive),
                (reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState));
            Assert.Equal((System.Xml.XmlNodeType.Attribute, "a", "A&\"", 1, System.Xml.ReadState.Interactive),
                (native.NodeType, native.Name, native.Value, native.Depth, native.ReadState));
            reader.Close(); native.Close();
            if (bytes) AssertOpen(stream); else AssertOpen(text);
            AssertOpen(nativeInput);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_public_namespace_queries_use_current_scope_without_moving_the_cursor(bool bytes)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:outer'><p:c xmlns:p='urn:child' p:a='value'/><p:next/></r>";
        using var text = new TrackingTextReader(xml);
        using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateReader(input) : options.CreateReader(text);
        var resolver = Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
        Assert.True(reader.Read());
        var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        Assert.Equal("urn:root", root[""]); Assert.Equal("urn:outer", root["p"]);
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a", "urn:child"));
        var cursor = (reader.NodeType, reader.Name, reader.Value, reader.Depth);
        int calls = bytes ? input.Reads : text.Reads;
        var child = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        Assert.Equal("urn:child", child["p"]); child.Clear();
        Assert.Equal("urn:child", resolver.LookupNamespace("p"));
        Assert.Equal("p", resolver.LookupPrefix("urn:child"));
        Assert.Equal("urn:child", resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)["p"]);
        Assert.Equal("urn:outer", root["p"]);
        Assert.Equal(cursor, (reader.NodeType, reader.Name, reader.Value, reader.Depth));
        Assert.Equal(calls, bytes ? input.Reads : text.Reads);
        Assert.True(reader.MoveToElement()); Assert.True(reader.Read());
        Assert.Equal("next", reader.LocalName); Assert.Equal("urn:outer", reader.NamespaceURI);
        while (reader.Read()) { }
        reader.Close();
        if (bytes) AssertOpen(input); else AssertOpen(text);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_public_internal_DTD_normalizes_defaults_and_expands_a_simple_entity(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS ' one  two '><!ENTITY word 'hello'>]><r>&word;</r>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64 };
        using (var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text))
        {
            Assert.IsType<DepthLimitedXmlReader>(reader);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("r", reader.Name);
            Assert.Equal("one two", reader.GetAttribute("a"));
            Assert.True(reader.MoveToAttribute("a")); Assert.True(reader.IsDefault);
            Assert.True(reader.MoveToElement());
            Assert.Equal("hello", reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        if (!bytes) Assert.Equal(-1, text.Peek());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_external_subset_policy_is_an_exact_normalized_parser_failure(bool bytes)
    {
        const string xml = "<!DOCTYPE r SYSTEM 'urn:local:unavailable'><r/>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var failure = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = bytes ? new XmlSerializerOptions { AllowDtd = true }.CreateReader(stream) : new XmlSerializerOptions { AllowDtd = true }.CreateReader(text);
            while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
        });
        var cause = AssertPublicFailure(failure, Code.ExternalResource);
        Assert.Equal("External XML entities and DTDs are not permitted.", cause.RawMessage);
        if (bytes) AssertOpen(stream); else AssertOpen(text);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_syntax_error_preserves_exact_private_cause_and_physical_location(bool bytes)
    {
        const string xml = "\n<r></s>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        var error = Assert.Throws<XmlProcessingException>(() => { while (reader.Read()) { } });
        var cause = AssertPublicFailure(error, Code.MalformedDocument);
        Assert.Equal("End element does not match its start element/entity.", cause.RawMessage);
        Assert.Equal(2, error.LineNumber); Assert.Equal(8, error.LinePosition);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        int calls = bytes ? stream.Reads : text.Reads;
        Assert.False(reader.Read()); Assert.False(reader.Read()); Assert.Equal(calls, bytes ? stream.Reads : text.Reads);
        reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        using var privateText = new StringReader(xml);
        using var privateReader = new XmlSerializerOptions().CreateCandidateReader(privateText);
        var raw = Assert.Throws<Failure>(() => { while (privateReader.Read()) { } });
        Assert.Equal(cause.Code, raw.Code); Assert.Equal(cause.RawMessage, raw.RawMessage);
        Assert.Equal(cause.Location, raw.Location);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Reader_selection_copies_and_freezes_with_actual_context_options(bool native)
    {
        Assert.Equal(Xml10Edition.Fifth, new XmlSerializerOptions().XmlEdition);
        Assert.Equal(Xml10Edition.Fifth, XmlSerializerOptions.Default.XmlEdition);
        Assert.Equal(Xml10Edition.Fifth, new TestContext().Options.XmlEdition);
        // Retired native argument retains row identity, not a shipping backend choice.
        var edition = native ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        var alternate = native ? Xml10Edition.Fifth : Xml10Edition.Fourth;
        var source = new XmlSerializerOptions { XmlEdition = edition };
        var copy = new XmlSerializerOptions(source);
        Assert.False(source.IsReadOnly); Assert.False(copy.IsReadOnly);
        Assert.Equal(edition, copy.XmlEdition);
        source.XmlEdition = alternate;
        Assert.Equal(alternate, source.XmlEdition); Assert.Equal(edition, copy.XmlEdition);
        copy.XmlEdition = alternate;
        source.XmlEdition = edition;
        Assert.Equal(alternate, copy.XmlEdition); Assert.Equal(edition, source.XmlEdition);
        copy.XmlEdition = edition;
        var context = new TestContext(copy);
        Assert.Same(copy, context.Options); Assert.True(copy.IsReadOnly);
        Assert.Equal(edition, context.Options.XmlEdition);
        Assert.Throws<InvalidOperationException>(() => copy.XmlEdition = alternate);
        byte[] wire = Wire("latin1", false, "iso-8859-1", "<String>é</String>");
        using var input = new ShortInput(wire, 1);
        var cause = AssertPublicFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(input, context)), Code.UnsupportedEncoding);
        Assert.Equal("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.", cause.RawMessage);
        AssertOpen(input);
        var frozenCopy = new XmlSerializerOptions(copy);
        Assert.False(frozenCopy.IsReadOnly); Assert.Equal(edition, frozenCopy.XmlEdition);
        frozenCopy.XmlEdition = alternate;
        Assert.Equal(alternate, frozenCopy.XmlEdition); Assert.Equal(edition, copy.XmlEdition);
        if (native)
        {
            using var historicalInput = new ShortInput(wire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.Equal("String", reader.LocalName); Assert.Equal("", reader.NamespaceURI);
                Assert.Equal("é", reader.ReadElementContentAsString());
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            AssertOpen(historicalInput);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_factory_policy_causes_have_separate_small_relaxed_controls(bool bytes)
    {
        foreach (string policy in new[] { "document", "entity", "depth", "dtd" })
        {
            string xml = policy is "entity" or "dtd" ? "<!DOCTYPE r [<!ENTITY word 'hello'>]><r>&word;</r>" : "<r><c/></r>";
            var options = new XmlSerializerOptions { AllowDtd = string.Equals(policy, "entity", StringComparison.Ordinal), MaxCharactersInDocument = string.Equals(policy, "document", StringComparison.Ordinal) ? 8 : 512,
                MaxCharactersFromEntities = string.Equals(policy, "entity", StringComparison.Ordinal) ? 4 : 64, MaxDepth = string.Equals(policy, "depth", StringComparison.Ordinal) ? 1 : 8 };
            using var text = new TrackingTextReader(xml);
            using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            var failure = Assert.Throws<XmlProcessingException>(() =>
            {
                using var reader = bytes ? options.CreateReader(input) : options.CreateReader(text);
                while (reader.Read()) { }
            });
            var expected = policy switch { "document" => Code.DocumentLimit, "entity" => Code.EntityLimit, "depth" => Code.ElementNestingLimit, _ => Code.DtdProhibited };
            AssertPublicFailure(failure, expected);
            Assert.True(options.IsReadOnly);
            if (bytes) AssertOpen(input); else AssertOpen(text);
            var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64, MaxDepth = 8 };
            using var goodText = new TrackingTextReader(xml);
            using var goodBytes = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            using var good = bytes ? relaxed.CreateReader(goodBytes) : relaxed.CreateReader(goodText);
            while (good.Read()) { }
            Assert.True(good.EOF);
            good.Close();
            if (bytes) AssertOpen(goodBytes); else AssertOpen(goodText);
        }
    }

    [Fact]
    public void Decoded_text_keeps_its_characters_even_when_the_byte_declaration_is_excluded()
    {
        string xml = Declaration("iso-8859-1") + "<String>Ω😀</String>";
        using var text = new TrackingTextReader(xml);
        using (var reader = new XmlSerializerOptions().CreateReader(text))
        {
            reader.MoveToContent(); Assert.Equal("Ω😀", reader.ReadElementContentAsString()); Assert.False(reader.Read());
        }
        AssertOpen(text);
        Assert.Equal(-1, text.Peek());
        Assert.Equal("Ω😀", S.Deserialize<string>(xml));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_public_factories_preserve_Fifth_Edition_element_and_attribute_names(bool bytes)
    {
        foreach (string name in new[] { "name", "\u037F", "\U00010000", "a\u0300" })
        {
            string xml = "<" + name + " " + name + "='value'></" + name + ">";
            using var text = new TrackingTextReader(xml);
            using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            using (var reader = bytes ? XmlSerializerOptions.Default.CreateReader(input) : XmlSerializerOptions.Default.CreateReader(text))
            {
                Assert.IsType<DepthLimitedXmlReader>(reader);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
                Assert.Equal(name, reader.Name); Assert.Equal(name, reader.LocalName);
                Assert.Equal("value", reader.GetAttribute(name));
                Assert.True(reader.MoveToAttribute(name)); Assert.Equal(name, reader.LocalName);
                Assert.True(reader.MoveToElement());
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
                Assert.Equal(name, reader.Name); Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            if (bytes) AssertOpen(input); else AssertOpen(text);
        }
    }

    [Theory]
    [InlineData("<r/>", true)]
    [InlineData("<?xml version='1.0'?><!--before--><?probe data?><r a='&amp;'><c/>text<![CDATA[more]]></r><!--after-->", true)]
    [InlineData("<r> &lt; &#65; </r>", true)]
    [InlineData("<1r/>", false)]
    [InlineData("<r 1a='v'/>", false)]
    [InlineData("<r a='1' a='2'/>", false)]
    [InlineData("<r a=value/>", false)]
    [InlineData("<r></s>", false)]
    [InlineData("<r>", false)]
    [InlineData("<r/><s/>", false)]
    [InlineData("<r>&missing;</r>", false)]
    public void Default_public_factories_accept_valid_grammar_and_reject_invalid_grammar(string xml, bool valid)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new TrackingTextReader(xml);
            using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            void Drain()
            {
                using var reader = bytes ? XmlSerializerOptions.Default.CreateReader(input) : XmlSerializerOptions.Default.CreateReader(text);
                while (reader.Read()) { }
                Assert.True(reader.EOF);
            }
            if (valid) Drain();
            else Assert.IsType<Failure>(Assert.Throws<XmlProcessingException>(Drain).InnerException);
            if (bytes) AssertOpen(input); else AssertOpen(text);
        }
    }

    [Theory]
    [InlineData("utf8", "C328")]
    [InlineData("utf8", "C3")]
    [InlineData("le", "00DC")]
    [InlineData("le", "00D8")]
    [InlineData("le", "61")]
    [InlineData("be", "DC00")]
    [InlineData("be", "D800")]
    [InlineData("be", "00")]
    public void Default_public_byte_factory_rejects_ordinary_malformed_and_truncated_code_units(string order, string suffix)
    {
        byte[] wire = Wire(order, !string.Equals(order, "utf8", StringComparison.Ordinal), null, "<r>").Concat(Convert.FromHexString(suffix)).ToArray();
        using var input = new ShortInput(wire, 1);
        var error = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = XmlSerializerOptions.Default.CreateReader(input);
            while (reader.Read()) { }
        });
        var cause = AssertPublicFailure(error, Code.InvalidEncoding);
        Assert.IsType<DecoderFallbackException>(cause.InnerException);
        AssertOpen(input);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_public_factories_normalize_literal_line_endings_but_preserve_character_references(bool bytes)
    {
        const string xml = "<r a='a\tb\nc\rd\r\ne&#x9;&#xA;&#xD;'>a\rb\r\nc<![CDATA[d\re\r\nf]]>&#xD;&#xA;</r>";
        using var text = new TrackingTextReader(xml);
        using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        using (var reader = bytes ? XmlSerializerOptions.Default.CreateReader(input) : XmlSerializerOptions.Default.CreateReader(text))
        {
            Assert.True(reader.Read()); Assert.Equal("a b c d e\t\n\r", reader.GetAttribute("a"));
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("a\nb\nc", reader.Value);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.CDATA, reader.NodeType); Assert.Equal("d\ne\nf", reader.Value);
            Assert.True(reader.Read()); Assert.Equal("\r\n", reader.Value);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.False(reader.Read()); Assert.True(reader.EOF);
        }
        if (bytes) AssertOpen(input); else AssertOpen(text);
    }

    private static Failure AssertPublicFailure(XmlProcessingException error, Code code)
    {
        Assert.IsType<XmlProcessingException>(error); // Not the private ParserFailure subclass.
        var cause = Assert.IsType<Failure>(error.InnerException);
        Assert.Equal(code, cause.Code);
        Assert.Equal(cause.LineNumber, error.LineNumber); Assert.Equal(cause.LinePosition, error.LinePosition);
        Assert.True(error.LineNumber > 0); Assert.True(error.LinePosition > 0);
        Assert.Equal(new XmlProcessingException(cause.RawMessage, cause, cause.LineNumber, cause.LinePosition).Message, error.Message);
        return cause;
    }

    private static string Declaration(string name) => "<?xml version='1.0' encoding='" + name + "'?>";
    private static byte[] Wire(string order, bool bom, string? declaration, string body)
    {
        Encoding encoding = order switch
        {
            "le" => new UnicodeEncoding(false, true, true), "be" => new UnicodeEncoding(true, true, true),
            "utf32le" => new UTF32Encoding(false, true, true), "utf32be" => new UTF32Encoding(true, true, true),
            "latin1" => Encoding.Latin1, _ => new UTF8Encoding(true, true)
        };
        return (bom ? encoding.GetPreamble() : []).Concat(encoding.GetBytes((declaration is null ? "" : Declaration(declaration)) + body)).ToArray();
    }
    private static void AssertOpen(ShortInput input) { Assert.True(input.CanRead); Assert.Equal(0, input.Disposals); Assert.Equal(0, input.ActiveReads); }

    private static void AssertOpen(TrackingTextReader input)
    {
        Assert.Equal(0, input.Disposals);
        Assert.True(input.Reads > 0);
        _ = input.Peek(); // Still callable after the XML reader has closed.
    }

    private sealed class TrackingTextReader(string text) : StringReader(text)
    {
        internal int Reads, Disposals;
        public override int Read() { Reads++; return base.Read(); }
        public override int Read(char[] buffer, int index, int count) { Reads++; return base.Read(buffer, index, count); }
        public override int Read(Span<char> buffer) { Reads++; return base.Read(buffer); }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }

    private sealed class ShortInput(byte[] bytes, int chunk, bool asyncOnly = false) : Stream
    {
        private readonly MemoryStream inner = new(bytes, writable: false);
        internal int Reads, AsyncReads, ActiveReads, Disposals;
        internal CancellationTokenSource? CancelOnSecondRead;
        internal CancellationToken LastToken { get; private set; }
        public override bool CanRead => Disposals == 0;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous fallback");
            Reads++;
            return inner.Read(buffer[..Math.Min(chunk, buffer.Length)]);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            ActiveReads++; AsyncReads++; LastToken = token;
            try
            {
                if (AsyncReads == 1) await Task.Yield();
                if (AsyncReads == 2) CancelOnSecondRead?.Cancel();
                token.ThrowIfCancellationRequested();
                return inner.Read(buffer.Span[..Math.Min(chunk, buffer.Length)]);
            }
            finally { ActiveReads--; }
        }
        protected override void Dispose(bool disposing) { Disposals++; if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
