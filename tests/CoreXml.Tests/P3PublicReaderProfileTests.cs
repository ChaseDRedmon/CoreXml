using System.Text;
using CoreXml;
using XmlTools.Shared.HistoricalNativeReader;
using S = CoreXml.XmlSerializer;
using Failure = CoreXml.Internal.Reader.ParserFailure;
using Code = CoreXml.Internal.Reader.ParserErrorCode;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Ordinary finite inputs only. These are authored expectations, not executed gate evidence.
public sealed class P3PublicReaderProfileTests
{
    public static IEnumerable<TestCaseData> PublicEncodings =>
    [
        new("utf8", false, null), new("utf8", true, null),
        new("utf8", false, "utf-8"), new("utf8", true, "uTf-8"),
        new("le", true, null), new("be", true, null),
        new("le", true, "utf-16"), new("be", true, "UTF-16"),
        new("le", false, "utf-16le"), new("be", false, "utf-16be"),
        new("le", true, "utf-16le"), new("be", true, "utf-16be")
    ];
    [TestCaseSource(nameof(PublicEncodings))]
    public void Default_byte_factories_and_serializer_entries_accept_the_specified_profile(string order, bool bom, string? declaration)
    {
        byte[] wire = Wire(order, bom, declaration, "<String>éΩ😀</String>");
        foreach (int chunk in new[] { 1, 2, 31 })
        {
            using var input = new ShortInput(wire, chunk);
            var options = new XmlSerializerOptions();
            using (var reader = options.CreateReader(input))
            {
                reader.ShouldBeOfType<DepthLimitedXmlReader>();
                options.IsReadOnly.ShouldBeTrue();
                reader.Settings.ShouldNotBeNull(); // Candidate provenance, not a native comparison.
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.ReadElementContentAsString().ShouldBe("éΩ😀");
                reader.Read().ShouldBeFalse();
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
                value.ShouldBe("éΩ😀");
                AssertOpen(source);
            }
        }
        S.Deserialize<string>(wire.AsSpan()).ShouldBe("éΩ😀");
        using var privateInput = new ShortInput(wire, 1);
        using (var privateReader = new XmlSerializerOptions().CreateCandidateReader(privateInput))
            S.Deserialize<string>(privateReader).ShouldBe("éΩ😀");
        AssertOpen(privateInput);
    }
    [TestCaseSource(nameof(PublicEncodings))]
    public async Task Actual_public_async_scalar_and_list_select_the_default_candidate_without_sync_IO(string order, bool bom, string? declaration)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(Wire(order, bom, declaration, "<String>éΩ😀</String>"), 1, asyncOnly: true);
        (await S.DeserializeAsync<string>(scalar, cancellationToken: deadline.Token)).ShouldBe("éΩ😀");
        (scalar.AsyncReads > 0).ShouldBeTrue();
        AssertOpen(scalar);
        using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>éΩ😀</Item><Item>next</Item></List>"), 2, asyncOnly: true);
        var values = new List<string?>();
        await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, cancellationToken: deadline.Token)) values.Add(value);
        NUnit.Framework.Assert.That(values, Is.EqualTo(new[] { "éΩ😀", "next" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        (list.AsyncReads > 0).ShouldBeTrue();
        AssertOpen(list);
    }
    [TestCase("latin1","iso-8859-1","é")]
    [TestCase("latin1","latin1","é")]
    [TestCase("utf8","us-ascii","plain")]
    [TestCase("utf8","unicode-1-1-utf-8","é")]
    [TestCase("le","unicode","é")]
    [TestCase("be","unicodeFFFE","é")]
    [TestCase("utf32le","utf-32","é")]
    [TestCase("utf32be","utf-32","é")]
    public async Task Public_profile_exclusions_do_not_narrow_the_private_finite_reader(string order, string declaration, string value)
    {
        bool bom = order is "le" or "be" or "utf32le" or "utf32be";
        byte[] wire = Wire(order, bom, declaration, "<String>" + value + "</String>");
        using var input = new ShortInput(wire, 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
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
            reader.ReadElementContentAsString().ShouldBe(value);
            reader.Read().ShouldBeFalse();
        }
        AssertOpen(privateInput);
        using var privateText = new StringReader(Declaration(declaration) + "<String>" + value + "</String>");
        using (var textReader = new XmlSerializerOptions().CreateCandidateReader(privateText))
            S.Deserialize<string>(textReader).ShouldBe(value);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(wire, 1, asyncOnly: true);
        AssertPublicFailure(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(scalar, cancellationToken: deadline.Token); }), Code.UnsupportedEncoding);
        AssertOpen(scalar);
        using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>" + value + "</Item></List>"), 1, asyncOnly: true);
        AssertPublicFailure(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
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
    [TestCaseSource(nameof(PrivateOnlyEncodings))]
    public void Full_private_encoding_allowlist_is_a_separate_control_not_a_public_decoder_fallback(string order, bool bom, string declaration, string value)
    {
        byte[] wire = Wire(order, bom, declaration, "<String>" + value + "</String>");
        using var input = new ShortInput(wire, 1);
        using (var privateReader = new XmlSerializerOptions().CreateCandidateReader(input))
            S.Deserialize<string>(privateReader).ShouldBe(value);
        AssertOpen(input);
        using var excluded = new ShortInput(wire, 1);
        AssertPublicFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(excluded)), Code.UnsupportedEncoding);
        AssertOpen(excluded);
    }
    [TestCase("le",false,"utf-16")]
    [TestCase("be",false,"utf-16")]
    [TestCase("le",true,"utf-16be")]
    [TestCase("be",true,"utf-16le")]
    [TestCase("utf8",true,"utf-16")]
    public void Public_spec_declarations_require_the_matching_signature_and_generic_UTF16_mark(string order, bool bom, string declaration)
    {
        using var input = new ShortInput(Wire(order, bom, declaration, "<String>value</String>"), 1);
        AssertPublicFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(input)), Code.InvalidEncoding);
        AssertOpen(input);
    }

    public static IEnumerable<TestCaseData> DeclarationPrecedence =>
    [
        // Recognized contradictions win over the smaller public declaration allowlist.
        new("utf8", true, "iso-8859-1", true), // Original hst-lhs-007 family.
        new("utf8", true, "ASCII", true),
        new("utf8", true, "unicode", true),
        new("utf8", true, "ucs-2", true),
        new("utf8", true, "utf-32", true),
        new("le", true, "latin1", true),
        new("be", true, "us-ascii", true),
        new("le", true, "unicodeFFFE", true),
        new("be", true, "unicode", true),
        new("le", true, "ucs-4", true),
        new("be", true, "utf-32le", true),
        new("le", false, "iso-8859-1", true),
        new("be", false, "ascii", true),
        new("le", false, "unicodefffe", true),
        new("be", false, "unicode-1-1-utf-8", true),
        new("be", false, "iso-10646-ucs-4", true),
        // Matching aliases remain excluded: classification must not widen the decoder profile.
        new("utf8", true, "unicode-1-1-utf-8", false),
        new("le", true, "unicode", false),
        new("be", true, "unicodeFFFE", false),
        new("le", false, "ucs-2", false),
        new("be", false, "iso-10646-ucs-2", false),
        // Unknown and overbound but grammatically valid EncNames cannot prove a conflict.
        new("utf8", true, "x-ordinary-codec", false),
        new("be", true, "x-ordinary-codec", false),
        new("le", false, "x-ordinary-codec-name", false), // 21 characters; folding bound is 19.
        // Default BOMless UTF-8 alone is not an authoritative signature.
        new("utf8", false, "iso-8859-1", false),
        new("utf8", false, "ascii", false),
        new("utf8", false, "unicodefffe", false),
        new("utf8", false, "ucs-2", false),
        new("utf8", false, "utf-32", false)
    ];
    [TestCaseSource(nameof(DeclarationPrecedence))]
    public async Task Public_declaration_precedence_is_shared_by_actual_sync_and_async_entries(
        string order, bool bom, string declaration, bool conflict)
    {
        Code expected = conflict ? Code.InvalidEncoding : Code.UnsupportedEncoding;
        void Check(XmlProcessingException error)
        {
            var cause = AssertPublicFailure(error, expected);
            cause.LineNumber.ShouldBe(1);
            cause.LinePosition.ShouldBe(Declaration(declaration).Length + 1);
            if (!conflict)
                cause.RawMessage.ShouldBe("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        byte[] wire = Wire(order, bom, declaration, "<String>éΩ😀</String>");
        foreach (var options in new[] { XmlSerializerOptions.Default, new XmlSerializerOptions
            { MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024, MaxDepth = 16 } })
        {
            options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
            foreach (int chunk in new[] { 1, 31 })
            {
                using var factory = new ShortInput(wire, chunk);
                Check(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                {
                    using var reader = options.CreateReader(factory);
                    while (reader.Read()) { }
                }));
                AssertOpen(factory);
                using var sync = new ShortInput(wire, chunk);
                Check(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(sync, options)));
                AssertOpen(sync);
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var scalar = new ShortInput(wire, 1, asyncOnly: true);
            Check(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                { await S.DeserializeAsync<string>(scalar, options, deadline.Token); }));
            (scalar.AsyncReads > 0).ShouldBeTrue();
            AssertOpen(scalar);
            using var list = new ShortInput(Wire(order, bom, declaration, "<List><Item>éΩ😀</Item></List>"), 1, asyncOnly: true);
            var values = new List<string?>();
            Check(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, options, deadline.Token)) values.Add(value);
            }));
            values.ShouldBeEmpty();
            (list.AsyncReads > 0).ShouldBeTrue();
            AssertOpen(list);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Explicit_native_selection_preserves_declared_latin1_for_actual_scalar_and_list(bool native)
    {
        // Retired native selector: true now selects owned Fourth, false Fifth; row identity remains.
        var edition = native ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        var options = new XmlSerializerOptions { XmlEdition = edition };
        byte[] scalarWire = Wire("latin1", false, "iso-8859-1", "<String>é</String>");
        byte[] listWire = Wire("latin1", false, "iso-8859-1", "<List><Item>é</Item></List>");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scalar = new ShortInput(scalarWire, 1, asyncOnly: true);
        var scalarCause = AssertPublicFailure(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            { await S.DeserializeAsync<string>(scalar, options, deadline.Token); }), Code.UnsupportedEncoding);
        scalarCause.RawMessage.ShouldBe("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        options.IsReadOnly.ShouldBeTrue(); options.XmlEdition.ShouldBe(edition);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = native ? Xml10Edition.Fifth : Xml10Edition.Fourth);
        (scalar.AsyncReads > 0).ShouldBeTrue(); scalar.Reads.ShouldBe(0);
        AssertOpen(scalar);
        using var list = new ShortInput(listWire, 1, asyncOnly: true);
        var values = new List<string?>();
        async Task ReadList()
        {
            await foreach (var value in S.DeserializeAsyncEnumerable<string>(list, options, deadline.Token)) values.Add(value);
        }
        var listCause = AssertPublicFailure(await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(ReadList), Code.UnsupportedEncoding);
        listCause.RawMessage.ShouldBe("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        values.ShouldBeEmpty();
        (list.AsyncReads > 0).ShouldBeTrue(); list.Reads.ShouldBe(0);
        AssertOpen(list);
        if (native)
        {
            // Separate nonshipping decoder positives, never native async or serializer binding.
            using var historicalScalar = new ShortInput(scalarWire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalScalar, new XmlSerializerOptions()))
            {
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.LocalName.ShouldBe("String"); reader.NamespaceURI.ShouldBe("");
                reader.ReadElementContentAsString().ShouldBe("é");
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            AssertOpen(historicalScalar);
            using var historicalList = new ShortInput(listWire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalList, new XmlSerializerOptions()))
            {
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.LocalName.ShouldBe("List"); reader.NamespaceURI.ShouldBe("");
                reader.ReadStartElement();
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.LocalName.ShouldBe("Item"); reader.NamespaceURI.ShouldBe("");
                reader.ReadElementContentAsString().ShouldBe("é");
                reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                reader.LocalName.ShouldBe("List"); reader.NamespaceURI.ShouldBe("");
                reader.ReadEndElement(); reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            AssertOpen(historicalList);
        }
    }
    [TestCase(false,false)] [TestCase(true,false)]
    [TestCase(false,true)] [TestCase(true,true)]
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
            await Should.ThrowAsync<OperationCanceledException>(async () =>
            {
                if (list)
                    await foreach (var ignored in S.DeserializeAsyncEnumerable<string>(input, options, cancellation.Token)) { }
                else await S.DeserializeAsync<string>(input, options, cancellation.Token);
            });
            input.ActiveReads.ShouldBe(0);
            if (beforeRead) input.AsyncReads.ShouldBe(0);
            else { input.AsyncReads.ShouldBe(2); input.LastToken.IsCancellationRequested.ShouldBeTrue(); }
            AssertOpen(input);
        }
    }
    [TestCase(false,false)] [TestCase(true,false)]
    [TestCase(false,true)] [TestCase(true,true)]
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
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            reader.Name.ShouldBe("r");
            string expected = "<?" + target + " " + data + "?>";
            (outer ? reader.ReadOuterXml() : reader.ReadInnerXml()).ShouldBe(outer ? "<r>" + expected + "</r>" : expected);
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("next");
            reader.IsEmptyElement.ShouldBeTrue();
            while (reader.Read()) { }
            reader.EOF.ShouldBeTrue();
            reader.Close();
            if (bytes) AssertOpen(stream); else AssertOpen(text);
        }
    }
    [TestCase(false,false,false)] [TestCase(true,false,false)]
    [TestCase(false,true,false)] [TestCase(true,true,false)]
    [TestCase(false,false,true)] [TestCase(true,false,true)]
    [TestCase(false,true,true)] [TestCase(true,true,true)]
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
            (await reader.ReadAsync()).ShouldBeTrue(); (await reader.ReadAsync()).ShouldBeTrue();
            (await native.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
        }
        else
        {
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            native.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        }
        ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth)).ShouldBe((CoreXmlNodeType.Element, "p:r", "urn:p", 1));
        ((native.NodeType, native.Name, native.NamespaceURI, native.Depth)).ShouldBe((System.Xml.XmlNodeType.Element, "p:r", "urn:p", 1));
        string actual = awaited
            ? await (outer ? reader.ReadOuterXmlAsync() : reader.ReadInnerXmlAsync())
            : outer ? reader.ReadOuterXml() : reader.ReadInnerXml();
        string comparison = awaited
            ? await (outer ? native.ReadOuterXmlAsync() : native.ReadInnerXmlAsync())
            : outer ? native.ReadOuterXml() : native.ReadInnerXml();
        actual.ShouldBe(expected);
        comparison.ShouldBe(expected);
        actual.ShouldBe(comparison);
        ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth, reader.IsEmptyElement, reader.ReadState)).ShouldBe((CoreXmlNodeType.Element, "after", "", 1, true, CoreXmlReadState.Interactive));
        ((native.NodeType, native.Name, native.NamespaceURI, native.Depth, native.IsEmptyElement, native.ReadState)).ShouldBe((System.Xml.XmlNodeType.Element, "after", "", 1, true, System.Xml.ReadState.Interactive));
        reader.Close(); native.Close();
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        nativeInput.Disposals.ShouldBe(0);
        _ = nativeInput.Peek();
    }
    [TestCase(false,"A&amp;\"")]
    [TestCase(true,"a=\"A&amp;&quot;\"")]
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
            reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
            native.Read().ShouldBeTrue(); native.MoveToAttribute("a").ShouldBeTrue();
            string actual = outer ? reader.ReadOuterXml() : reader.ReadInnerXml();
            string comparison = outer ? native.ReadOuterXml() : native.ReadInnerXml();
            actual.ShouldBe(expected);
            comparison.ShouldBe(expected);
            ((reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState)).ShouldBe((CoreXmlNodeType.Attribute, "a", "A&\"", 1, CoreXmlReadState.Interactive));
            ((native.NodeType, native.Name, native.Value, native.Depth, native.ReadState)).ShouldBe((System.Xml.XmlNodeType.Attribute, "a", "A&\"", 1, System.Xml.ReadState.Interactive));
            reader.Close(); native.Close();
            if (bytes) AssertOpen(stream); else AssertOpen(text);
            AssertOpen(nativeInput);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_public_namespace_queries_use_current_scope_without_moving_the_cursor(bool bytes)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:outer'><p:c xmlns:p='urn:child' p:a='value'/><p:next/></r>";
        using var text = new TrackingTextReader(xml);
        using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateReader(input) : options.CreateReader(text);
        var resolver = reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
        reader.Read().ShouldBeTrue();
        var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        root[""].ShouldBe("urn:root"); root["p"].ShouldBe("urn:outer");
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a", "urn:child").ShouldBeTrue();
        var cursor = (reader.NodeType, reader.Name, reader.Value, reader.Depth);
        int calls = bytes ? input.Reads : text.Reads;
        var child = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        child["p"].ShouldBe("urn:child"); child.Clear();
        resolver.LookupNamespace("p").ShouldBe("urn:child");
        resolver.LookupPrefix("urn:child").ShouldBe("p");
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)["p"].ShouldBe("urn:child");
        root["p"].ShouldBe("urn:outer");
        ((reader.NodeType, reader.Name, reader.Value, reader.Depth)).ShouldBe(cursor);
        (bytes ? input.Reads : text.Reads).ShouldBe(calls);
        reader.MoveToElement().ShouldBeTrue(); reader.Read().ShouldBeTrue();
        reader.LocalName.ShouldBe("next"); reader.NamespaceURI.ShouldBe("urn:outer");
        while (reader.Read()) { }
        reader.Close();
        if (bytes) AssertOpen(input); else AssertOpen(text);
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_public_internal_DTD_normalizes_defaults_and_expands_a_simple_entity(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r a NMTOKENS ' one  two '><!ENTITY word 'hello'>]><r>&word;</r>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64 };
        using (var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text))
        {
            reader.ShouldBeOfType<DepthLimitedXmlReader>();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r");
            reader.GetAttribute("a").ShouldBe("one two");
            reader.MoveToAttribute("a").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue();
            reader.MoveToElement().ShouldBeTrue();
            reader.ReadElementContentAsString().ShouldBe("hello");
            reader.Read().ShouldBeFalse();
        }
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        if (!bytes) text.Peek().ShouldBe(-1);
    }
    [TestCase(false)] [TestCase(true)]
    public void Public_external_subset_policy_is_an_exact_normalized_parser_failure(bool bytes)
    {
        const string xml = "<!DOCTYPE r SYSTEM 'urn:local:unavailable'><r/>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = bytes ? new XmlSerializerOptions { AllowDtd = true }.CreateReader(stream) : new XmlSerializerOptions { AllowDtd = true }.CreateReader(text);
            while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
        });
        var cause = AssertPublicFailure(failure, Code.ExternalResource);
        cause.RawMessage.ShouldBe("External XML entities and DTDs are not permitted.");
        if (bytes) AssertOpen(stream); else AssertOpen(text);
    }
    [TestCase(false)] [TestCase(true)]
    public void Public_syntax_error_preserves_exact_private_cause_and_physical_location(bool bytes)
    {
        const string xml = "\n<r></s>";
        using var text = new TrackingTextReader(xml);
        using var stream = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
        var cause = AssertPublicFailure(error, Code.MalformedDocument);
        cause.RawMessage.ShouldBe("End element does not match its start element/entity.");
        error.LineNumber.ShouldBe(2); error.LinePosition.ShouldBe(8);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        int calls = bytes ? stream.Reads : text.Reads;
        reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); (bytes ? stream.Reads : text.Reads).ShouldBe(calls);
        reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        if (bytes) AssertOpen(stream); else AssertOpen(text);
        using var privateText = new StringReader(xml);
        using var privateReader = new XmlSerializerOptions().CreateCandidateReader(privateText);
        var raw = ShouldlyTestExtensions.ShouldThrowExact<Failure>(() => { while (privateReader.Read()) { } });
        raw.Code.ShouldBe(cause.Code); raw.RawMessage.ShouldBe(cause.RawMessage);
        raw.Location.ShouldBe(cause.Location);
    }
    [TestCase(false)] [TestCase(true)]
    public void Reader_selection_copies_and_freezes_with_actual_context_options(bool native)
    {
        new XmlSerializerOptions().XmlEdition.ShouldBe(Xml10Edition.Fifth);
        XmlSerializerOptions.Default.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        new TestContext().Options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        // Retired native argument retains row identity, not a shipping backend choice.
        var edition = native ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        var alternate = native ? Xml10Edition.Fifth : Xml10Edition.Fourth;
        var source = new XmlSerializerOptions { XmlEdition = edition };
        var copy = new XmlSerializerOptions(source);
        source.IsReadOnly.ShouldBeFalse(); copy.IsReadOnly.ShouldBeFalse();
        copy.XmlEdition.ShouldBe(edition);
        source.XmlEdition = alternate;
        source.XmlEdition.ShouldBe(alternate); copy.XmlEdition.ShouldBe(edition);
        copy.XmlEdition = alternate;
        source.XmlEdition = edition;
        copy.XmlEdition.ShouldBe(alternate); source.XmlEdition.ShouldBe(edition);
        copy.XmlEdition = edition;
        var context = new TestContext(copy);
        context.Options.ShouldBeSameAs(copy); copy.IsReadOnly.ShouldBeTrue();
        context.Options.XmlEdition.ShouldBe(edition);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => copy.XmlEdition = alternate);
        byte[] wire = Wire("latin1", false, "iso-8859-1", "<String>é</String>");
        using var input = new ShortInput(wire, 1);
        var cause = AssertPublicFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(input, context)), Code.UnsupportedEncoding);
        cause.RawMessage.ShouldBe("The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        AssertOpen(input);
        var frozenCopy = new XmlSerializerOptions(copy);
        frozenCopy.IsReadOnly.ShouldBeFalse(); frozenCopy.XmlEdition.ShouldBe(edition);
        frozenCopy.XmlEdition = alternate;
        frozenCopy.XmlEdition.ShouldBe(alternate); copy.XmlEdition.ShouldBe(edition);
        if (native)
        {
            using var historicalInput = new ShortInput(wire, 1);
            using (var reader = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                reader.LocalName.ShouldBe("String"); reader.NamespaceURI.ShouldBe("");
                reader.ReadElementContentAsString().ShouldBe("é");
                reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            AssertOpen(historicalInput);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Public_factory_policy_causes_have_separate_small_relaxed_controls(bool bytes)
    {
        foreach (string policy in new[] { "document", "entity", "depth", "dtd" })
        {
            string xml = policy is "entity" or "dtd" ? "<!DOCTYPE r [<!ENTITY word 'hello'>]><r>&word;</r>" : "<r><c/></r>";
            var options = new XmlSerializerOptions { AllowDtd = string.Equals(policy, "entity", StringComparison.Ordinal), MaxCharactersInDocument = string.Equals(policy, "document", StringComparison.Ordinal) ? 8 : 512,
                MaxCharactersFromEntities = string.Equals(policy, "entity", StringComparison.Ordinal) ? 4 : 64, MaxDepth = string.Equals(policy, "depth", StringComparison.Ordinal) ? 1 : 8 };
            using var text = new TrackingTextReader(xml);
            using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using var reader = bytes ? options.CreateReader(input) : options.CreateReader(text);
                while (reader.Read()) { }
            });
            var expected = policy switch { "document" => Code.DocumentLimit, "entity" => Code.EntityLimit, "depth" => Code.ElementNestingLimit, _ => Code.DtdProhibited };
            AssertPublicFailure(failure, expected);
            options.IsReadOnly.ShouldBeTrue();
            if (bytes) AssertOpen(input); else AssertOpen(text);
            var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64, MaxDepth = 8 };
            using var goodText = new TrackingTextReader(xml);
            using var goodBytes = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            using var good = bytes ? relaxed.CreateReader(goodBytes) : relaxed.CreateReader(goodText);
            while (good.Read()) { }
            good.EOF.ShouldBeTrue();
            good.Close();
            if (bytes) AssertOpen(goodBytes); else AssertOpen(goodText);
        }
    }

    [Test]
    public void Decoded_text_keeps_its_characters_even_when_the_byte_declaration_is_excluded()
    {
        string xml = Declaration("iso-8859-1") + "<String>Ω😀</String>";
        using var text = new TrackingTextReader(xml);
        using (var reader = new XmlSerializerOptions().CreateReader(text))
        {
            reader.MoveToContent(); reader.ReadElementContentAsString().ShouldBe("Ω😀"); reader.Read().ShouldBeFalse();
        }
        AssertOpen(text);
        text.Peek().ShouldBe(-1);
        S.Deserialize<string>(xml).ShouldBe("Ω😀");
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_public_factories_preserve_Fifth_Edition_element_and_attribute_names(bool bytes)
    {
        foreach (string name in new[] { "name", "\u037F", "\U00010000", "a\u0300" })
        {
            string xml = "<" + name + " " + name + "='value'></" + name + ">";
            using var text = new TrackingTextReader(xml);
            using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
            using (var reader = bytes ? XmlSerializerOptions.Default.CreateReader(input) : XmlSerializerOptions.Default.CreateReader(text))
            {
                reader.ShouldBeOfType<DepthLimitedXmlReader>();
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
                reader.Name.ShouldBe(name); reader.LocalName.ShouldBe(name);
                reader.GetAttribute(name).ShouldBe("value");
                reader.MoveToAttribute(name).ShouldBeTrue(); reader.LocalName.ShouldBe(name);
                reader.MoveToElement().ShouldBeTrue();
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                reader.Name.ShouldBe(name); reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            }
            if (bytes) AssertOpen(input); else AssertOpen(text);
        }
    }
    [TestCase("<r/>",true)]
    [TestCase("<?xml version='1.0'?><!--before--><?probe data?><r a='&amp;'><c/>text<![CDATA[more]]></r><!--after-->",true)]
    [TestCase("<r> &lt; &#65; </r>",true)]
    [TestCase("<1r/>",false)]
    [TestCase("<r 1a='v'/>",false)]
    [TestCase("<r a='1' a='2'/>",false)]
    [TestCase("<r a=value/>",false)]
    [TestCase("<r></s>",false)]
    [TestCase("<r>",false)]
    [TestCase("<r/><s/>",false)]
    [TestCase("<r>&missing;</r>",false)]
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
                reader.EOF.ShouldBeTrue();
            }
            if (valid) Drain();
            else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(Drain).InnerException.ShouldBeOfType<Failure>();
            if (bytes) AssertOpen(input); else AssertOpen(text);
        }
    }
    [TestCase("utf8","C328")]
    [TestCase("utf8","C3")]
    [TestCase("le","00DC")]
    [TestCase("le","00D8")]
    [TestCase("le","61")]
    [TestCase("be","DC00")]
    [TestCase("be","D800")]
    [TestCase("be","00")]
    public void Default_public_byte_factory_rejects_ordinary_malformed_and_truncated_code_units(string order, string suffix)
    {
        byte[] wire = Wire(order, !string.Equals(order, "utf8", StringComparison.Ordinal), null, "<r>").Concat(Convert.FromHexString(suffix)).ToArray();
        using var input = new ShortInput(wire, 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = XmlSerializerOptions.Default.CreateReader(input);
            while (reader.Read()) { }
        });
        var cause = AssertPublicFailure(error, Code.InvalidEncoding);
        cause.InnerException.ShouldBeOfType<DecoderFallbackException>();
        AssertOpen(input);
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_public_factories_normalize_literal_line_endings_but_preserve_character_references(bool bytes)
    {
        const string xml = "<r a='a\tb\nc\rd\r\ne&#x9;&#xA;&#xD;'>a\rb\r\nc<![CDATA[d\re\r\nf]]>&#xD;&#xA;</r>";
        using var text = new TrackingTextReader(xml);
        using var input = new ShortInput(Encoding.UTF8.GetBytes(xml), 1);
        using (var reader = bytes ? XmlSerializerOptions.Default.CreateReader(input) : XmlSerializerOptions.Default.CreateReader(text))
        {
            reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe("a b c d e\t\n\r");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("a\nb\nc");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.CDATA); reader.Value.ShouldBe("d\ne\nf");
            reader.Read().ShouldBeTrue(); reader.Value.ShouldBe("\r\n");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
        }
        if (bytes) AssertOpen(input); else AssertOpen(text);
    }

    private static Failure AssertPublicFailure(XmlProcessingException error, Code code)
    {
        error.ShouldBeOfType<XmlProcessingException>(); // Not the private ParserFailure subclass.
        var cause = error.InnerException.ShouldBeOfType<Failure>();
        cause.Code.ShouldBe(code);
        error.LineNumber.ShouldBe(cause.LineNumber); error.LinePosition.ShouldBe(cause.LinePosition);
        (error.LineNumber > 0).ShouldBeTrue(); (error.LinePosition > 0).ShouldBeTrue();
        error.Message.ShouldBe(new XmlProcessingException(cause.RawMessage, cause, cause.LineNumber, cause.LinePosition).Message);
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
    private static void AssertOpen(ShortInput input) { input.CanRead.ShouldBeTrue(); input.Disposals.ShouldBe(0); input.ActiveReads.ShouldBe(0); }

    private static void AssertOpen(TrackingTextReader input)
    {
        input.Disposals.ShouldBe(0);
        (input.Reads > 0).ShouldBeTrue();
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
