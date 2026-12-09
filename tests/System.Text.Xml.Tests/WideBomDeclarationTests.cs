using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;

namespace SystemTextXml.Tests;

/// <summary>#148 historical direct guards and independent byte oracles for the current owned routes.</summary>
// Original test identities, rows and bytes remain. Historical controls use the relocated,
// nonshipping source; old native serializer binder/async effects are explicitly retired,
// not cloned or represented by the current public factory/sync/async scalar/list routes.
public sealed class WideBomDeclarationTests
{
    public static TheoryData<int, string> Matches => new()
    {
        { 0, "utf-16" }, { 0, "utf-16le" }, { 1, "utf-16" }, { 1, "utf-16be" },
        { 2, "utf-32" }, { 2, "utf-32le" }, { 3, "utf-32" }, { 3, "utf-32be" }
    };

    public static TheoryData<int, string> Conflicts => new()
    {
        { 0, "utf-16be" }, { 1, "utf-16le" }, { 2, "utf-32be" }, { 3, "utf-32le" },
        { 0, "utf-32" }, { 1, "utf-8" }, { 2, "utf-16" }, { 3, "utf-8" },
        { 0, "iso-8859-1" }, { 1, "us-ascii" }, { 2, "windows-1252" }, { 3, "latin1" }
    };

    [Theory]
    [MemberData(nameof(Matches))]
    public void Matched_generic_and_explicit_orders_pass_the_guard(int order, string name)
    {
        using var input = new Fragmented(Wire(order, "<String/>"), 1, false);
        using var observed = new BomObservingStream(input);
        Drain(observed, 1);
        using var reader = Guard(observed, name);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
    }

    [Theory]
    [MemberData(nameof(Conflicts))]
    public void Conflicts_are_rejected_by_guard_not_native_decoding(int order, string name)
    {
        // Native TextReader parsing accepts this declaration. Only the observed byte prefix
        // supplies the contradiction: this is a production behavior-change witness, not a
        // claim that native byte decoding reaches the declaration for every conflicting name.
        using var native = XmlReader.Create(new StringReader(Declaration(name) + "<String/>"));
        Assert.True(native.Read());
        Assert.Equal(XmlNodeType.XmlDeclaration, native.NodeType);
        foreach (int fragment in new[] { 1, 2, 4096 })
        foreach (int request in new[] { 1, 2, 4096 })
        {
            using var input = new Fragmented(Wire(order, "<String/>"), fragment, false);
            using var observed = new BomObservingStream(input);
            Assert.Equal(0, input.Reads); // Construction is passive.
            Assert.Equal(0, observed.Read(Array.Empty<byte>(), 0, 0));
            Drain(observed, request);
            using var reader = Guard(observed, name);
            var error = Assert.Throws<XmlException>(() => reader.Read());
            Assert.Contains("byte order mark", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.False(input.Closed);
        }
    }

    [Fact]
    public Task Mixed_encoding_document_native_accepts_is_rejected_by_bom_guard_on_all_routes() =>
        MixedEncodingDocument(bom: true);

    [Fact]
    public Task Mixed_encoding_document_native_accepts_is_rejected_by_signature_guard_on_all_routes() =>
        MixedEncodingDocument(bom: false);

    private static async Task MixedEncodingDocument(bool bom)
    {
        // One real byte document: UTF-16LE prolog (with/without its mark), then UTF-8 ASCII body.
        // Native switches decoders after the declaration and consumes the whole document.
        for (int route = 0; route < 4; route++)
        {
            string body = route == 3 ? "<List><Item>witness</Item></List>" : "<String>witness</String>";
            byte[] bytes = Wire(0, Declaration("utf-8"))
                .Concat(body.Select(c => checked((byte)c))).ToArray();
            if (!bom) bytes = bytes.Skip(2).ToArray();
            foreach (int fragment in new[] { 1, 2, 4096 })
            {
                using (var source = new Fragmented(bytes, fragment, false))
                using (var native = XmlReader.Create(source))
                {
                    Assert.True(native.Read());
                    Assert.Equal(XmlNodeType.XmlDeclaration, native.NodeType);
                    Assert.Equal("utf-8", native.GetAttribute("encoding"));
                    native.MoveToContent();
                    if (route == 3) { native.ReadStartElement("List"); native.MoveToContent(); }
                    Assert.Equal("witness", native.ReadElementContentAsString());
                    if (route == 3) native.ReadEndElement();
                    Assert.False(native.Read());
                    Assert.True(native.EOF);
                }
                // Preserve the genuine direct historical factory and mark/signature diagnosis.
                using (var historicalInput = new Fragmented(bytes, fragment, false))
                {
                    using var reader = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions());
                    var historicalError = Assert.Throws<XmlException>(() => reader.Read());
                    Assert.Contains(bom ? "byte order mark" : "signature", historicalError.Message,
                        StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(bom ? "signature" : "byte order mark", historicalError.Message,
                        StringComparison.OrdinalIgnoreCase);
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                    Assert.False(reader.Read());
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                    Assert.False(historicalInput.Closed);
                }
                using var input = new Fragmented(bytes, fragment, route >= 2);
                XmlProcessingException error;
                if (route == 0)
                {
                    using var reader = new XmlSerializerOptions().CreateReader(input);
                    error = Assert.Throws<XmlProcessingException>(() => reader.Read());
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                    Assert.False(reader.Read());
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                }
                else
                    error = await Assert.ThrowsAsync<XmlProcessingException>(async () => { await Read(route, input); });
                // Current owned decoding intentionally has one conflict reason, not two diagnoses.
                AssertParserFailure(error, ParserErrorCode.InvalidEncoding,
                    "XML encoding declaration contradicts the byte-order mark or signature.");
                Assert.False(input.Closed);
                if (route >= 2) Assert.True(input.AsyncReads > 0);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Matches))]
    public async Task Matched_byte_documents_follow_native_support_on_all_routes(int order, string name)
    {
        for (int route = 0; route < 4; route++)
        foreach (int fragment in new[] { 1, 2, 4096 })
        foreach (bool bom in new[] { false, true })
        foreach (bool declaration in new[] { false, true })
        {
            byte[] bytes = Wire(order, (declaration ? Declaration(name) : "") + Body(route));
            if (!bom) bytes = bytes.Skip(order < 2 ? 2 : 4).ToArray();
            string? expected = null;
            var nativeError = Xunit.Record.Exception(() =>
            {
                using var source = new MemoryStream(bytes);
                using var native = XmlReader.Create(source);
                native.MoveToContent();
                if (route == 3) { native.ReadStartElement("List"); native.MoveToContent(); }
                expected = native.ReadElementContentAsString();
                while (native.Read()) { }
            });
            AssertHistoricalOutcome(bytes, fragment, route, expected, nativeError);
            if (nativeError is null) Assert.Equal("éΩ", expected);
            using var input = new Fragmented(bytes, fragment, route >= 2);
            if (order >= 2)
                AssertParserFailure(await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input)),
                    ParserErrorCode.UnsupportedEncoding, "Unsupported XML byte signature/order.");
            else if (!bom && !declaration)
                // SelectSignature recognizes UTF-16 without a mark only at '<?', not '<String/List'.
                // Default UTF-8 reaches the lexer: LE has NUL after '<'; BE starts with NUL.
                AssertParserFailure(await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input)),
                    ParserErrorCode.MalformedSubset, order == 0 ? "Invalid XML name character." : "Invalid XML character.");
            else if (!bom && string.Equals(name, "utf-16", StringComparison.Ordinal))
                AssertParserFailure(await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input)),
                    ParserErrorCode.InvalidEncoding, "Generic UTF-16 requires a matching byte-order mark.");
            else
                Assert.Equal("éΩ", await Read(route, input));
            Assert.False(input.Closed);
            if (route >= 2) Assert.True(input.AsyncReads > 0);
        }
    }

    [Theory]
    [InlineData(0, "unicode")]
    [InlineData(0, "UnIcOdE")]
    [InlineData(0, "unicodeFFFE")]
    [InlineData(1, "unicode")]
    [InlineData(1, "UnIcOdE")]
    [InlineData(1, "unicodeFFFE")]
    [InlineData(0, "x-stx-unknown-encoding")]
    [InlineData(1, "x-stx-unknown-encoding")]
    public async Task Unicode_alias_byte_documents_preserve_native_outcomes_on_all_routes(int order, string name)
    {
        for (int route = 0; route < 4; route++)
        foreach (int fragment in new[] { 1, 2, 4096 })
        foreach (bool bom in new[] { true, false })
        {
            byte[] bytes = Wire(order, Declaration(name) + Body(route));
            if (!bom) bytes = bytes.Skip(2).ToArray();
            string? expected = null;
            var nativeError = Xunit.Record.Exception(() =>
            {
                using var source = new Fragmented(bytes, fragment, false);
                using var native = XmlReader.Create(source);
                native.MoveToContent();
                if (route == 3) { native.ReadStartElement("List"); native.MoveToContent(); }
                expected = native.ReadElementContentAsString();
                if (route == 3) native.ReadEndElement();
                while (native.Read()) { }
                Assert.True(native.EOF);
            });
            // Swapped aliases may change historical decoding: retain the actual BCL value/error.
            AssertHistoricalOutcome(bytes, fragment, route, expected, nativeError);
            using var input = new Fragmented(bytes, fragment, route >= 2);
            var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input));
            bool opposite = order == 0 ? string.Equals(name, "unicodeFFFE", StringComparison.Ordinal) : name.Equals("unicode", StringComparison.OrdinalIgnoreCase);
            if (opposite)
                AssertParserFailure(error, ParserErrorCode.InvalidEncoding,
                    "XML encoding declaration contradicts the byte-order mark or signature.");
            else
                AssertOwnedFailure(error, ParserErrorCode.UnsupportedEncoding);
            Assert.False(input.Closed);
            if (route >= 2) Assert.True(input.AsyncReads > 0);
        }
    }

    [Theory]
    [InlineData("unicode")]
    [InlineData("UnIcOdE")]
    [InlineData("unicodeFFFE")]
    public void Unicode_aliases_are_not_classified_by_any_wide_mark(string name)
    {
        for (int order = 0; order < 4; order++)
        {
            using var source = new MemoryStream(Wire(order, "<String/>"));
            using var observed = new BomObservingStream(source);
            Drain(observed, 4096);
            Assert.False(observed.ConflictsWithDeclaration(name));
            Assert.False(observed.ConflictsWithDeclaration(new string('a', 100_000)));
            // The longest admitted alias still reaches the conflict policy.
            Assert.True(observed.ConflictsWithDeclaration("ISO_8859-1:1987"));
        }
    }

    [Theory]
    [MemberData(nameof(Conflicts))]
    public async Task Conflicting_byte_documents_reject_on_all_routes(int order, string name)
    {
        for (int route = 0; route < 4; route++)
        {
            byte[] bytes = Wire(order, Declaration(name) + Body(route));
            using (var historicalInput = new Fragmented(bytes, 1, false))
            {
                // Native decoding may reject first; the injected guard tests isolate its diagnosis.
                Assert.Throws<XmlException>(() => ReadHistorical(route, historicalInput));
                Assert.False(historicalInput.Closed);
            }
            using var input = new Fragmented(bytes, 1, route >= 2);
            var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input));
            if (order >= 2)
                AssertParserFailure(error, ParserErrorCode.UnsupportedEncoding, "Unsupported XML byte signature/order.");
            else
                AssertParserFailure(error, ParserErrorCode.InvalidEncoding, string.Equals(name, "utf-32"
, StringComparison.Ordinal) ? "UTF-32 declaration contradicts the byte signature."
                    : "XML encoding declaration contradicts the byte-order mark or signature.");
            Assert.False(input.Closed);
        }
    }

    [Fact]
    public void Incomplete_absent_and_swapped_ucs4_prefixes_establish_no_constraint()
    {
        byte[][] prefixes =
        [
            [], [0xff], [0xfe], [0x00], [0x00, 0x00], [0x00, 0x00, 0xfe],
            [0xef], [0xef, 0xbb], [0x00, 0x00, 0xff, 0xfe], [0xfe, 0xff, 0x00, 0x00],
            [0x3c, 0x53, 0x74, 0x72]
        ];
        foreach (byte[] prefix in prefixes)
        {
            using var source = new Fragmented(prefix, 1, false);
            using var observed = new BomObservingStream(source);
            Drain(observed, 2);
            using var reader = Guard(observed, "iso-8859-1");
            Assert.True(reader.Read());
        }
        // FF FE is already a complete UTF-16LE BOM, even if a later byte could
        // have extended it into UTF-32LE. It is intentionally not a no-BOM case.
    }

    [Fact]
    public void Current_position_unknown_names_and_decoded_text_preserve_compatibility()
    {
        for (int order = 0; order < 4; order++)
        {
            byte[] bytes = new byte[] { 0xef, 0xbb, 0xbf, 0x42 }.Concat(Wire(order, "<String/>")).ToArray();
            using var source = new MemoryStream(bytes) { Position = 4 };
            using var observed = new BomObservingStream(source);
            Drain(observed, 1);
            using (var unknown = Guard(observed, "x-stx-unknown-encoding")) Assert.True(unknown.Read());
            using var conflict = Guard(observed, "iso-8859-1");
            Assert.Throws<XmlException>(() => conflict.Read());
            Assert.True(source.CanRead);
        }
        using var text = new StringReader(Declaration("utf-32be") + "<String>éΩ</String>");
        using var reader = new XmlSerializerOptions().CreateReader(text);
        reader.MoveToContent();
        Assert.Equal("éΩ", reader.ReadElementContentAsString());
    }

    // These four literal prefixes are deliberately independent of Wire and production classification.
    private static readonly byte[][] WideSignatures =
    [
        [0x3c, 0x00, 0x3f, 0x00], // UTF-16LE
        [0x00, 0x3c, 0x00, 0x3f], // UTF-16BE
        [0x3c, 0x00, 0x00, 0x00], // UTF-32LE
        [0x00, 0x00, 0x00, 0x3c]  // UTF-32BE
    ];

    [Theory]
    [MemberData(nameof(Matches))]
    public void Bomless_signatures_accept_matched_generic_and_explicit_orders(int order, string name)
    {
        using var source = new Fragmented(WideSignatures[order], 1, false);
        using var observed = new BomObservingStream(source);
        Drain(observed, 1);
        using var reader = Guard(observed, name);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
    }

    [Theory]
    [MemberData(nameof(Conflicts))]
    public void Bomless_signatures_reject_finite_conflicts_with_distinct_diagnostic(int order, string name)
    {
        foreach (int fragment in new[] { 1, 2, 4096 })
        foreach (int request in new[] { 1, 2, 4096 })
        {
            using var source = new Fragmented(WideSignatures[order], fragment, false);
            using var observed = new BomObservingStream(source);
            Assert.Equal(0, source.Reads);
            Assert.Equal(0, observed.Read(Array.Empty<byte>(), 0, 0));
            Drain(observed, request);
            using var reader = Guard(observed, name);
            var error = Assert.Throws<XmlException>(() => reader.Read());
            Assert.Contains("signature", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("byte order mark", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.False(reader.Read());
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.False(source.Closed);
        }
    }

    [Fact]
    public void Incomplete_ambiguous_swapped_and_ascii_prefixes_are_not_wide_signatures()
    {
        byte[][] controls =
        [
            [], [0x3c], [0x3c, 0x00], [0x3c, 0x00, 0x00],
            [0x00], [0x00, 0x3c], [0x00, 0x3c, 0x00], [0x00, 0x00], [0x00, 0x00, 0x00],
            [0x00, 0x00, 0x3c, 0x00], [0x00, 0x3c, 0x00, 0x00], // UCS-4 2143/3412
            [0x3c, 0x3f, 0x78, 0x6d], [0x3c, 0x53, 0x74, 0x72]
        ];
        foreach (byte[] prefix in controls)
        foreach (int request in new[] { 1, 2, 4096 })
        {
            using var source = new Fragmented(prefix, 1, false);
            using var observed = new BomObservingStream(source);
            Drain(observed, request);
            using var reader = Guard(observed, "iso-8859-1");
            Assert.True(reader.Read());
        }
    }

    [Theory]
    [InlineData("unicode")]
    [InlineData("UnIcOdE")]
    [InlineData("unicodeFFFE")]
    [InlineData("x-stx-unknown-encoding")]
    public void Bomless_signatures_leave_unclassified_names_native(string name)
    {
        foreach (byte[] prefix in WideSignatures)
        {
            using var source = new MemoryStream(prefix);
            using var observed = new BomObservingStream(source);
            Drain(observed, 2);
            Assert.False(observed.ConflictsWithDeclaration(name));
            using var reader = Guard(observed, name);
            Assert.True(reader.Read());
        }
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("latin1")]
    [InlineData("ISO_8859-1")]
    public async Task Ascii_declaration_latin1_stream_is_not_a_wide_signature(string name)
    {
        // Retain the same no-BOM Latin1 bytes and historical value; the owned profile excludes Latin1.
        for (int route = 0; route < 4; route++)
        foreach (int fragment in new[] { 1, 2, 4096 })
        {
            string body = route == 3 ? "<List><Item>é</Item></List>" : "<String>é</String>";
            byte[] bytes = (Declaration(name) + body).Select(c => checked((byte)c)).ToArray();
            using var input = new Fragmented(bytes, fragment, route >= 2);
            using (var historicalInput = new Fragmented(bytes, fragment, false))
            {
                Assert.Equal("é", ReadHistorical(route, historicalInput));
                Assert.False(historicalInput.Closed);
            }
            AssertOwnedFailure(await Assert.ThrowsAsync<XmlProcessingException>(() => Read(route, input)),
                ParserErrorCode.UnsupportedEncoding);
            Assert.False(input.Closed);
            if (route >= 2) Assert.True(input.AsyncReads > 0);
        }
    }

    private static CoreXmlReader Guard(BomObservingStream transport, string name) =>
        new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(
            XmlReader.Create(new StringReader(Declaration(name) + "<String/>")), 64, transport));

    private static void Drain(Stream input, int request)
    {
        byte[] buffer = new byte[request + 4];
        // Alternate buffer-offset and Span requests; neither may observe untouched bytes.
        while (input.Read(buffer, 2, request) != 0)
            if (input.Read(buffer.AsSpan(1, request)) == 0) break;
    }

    private static string Declaration(string name) => $"<?xml version='1.0' encoding='{name}'?>";
    private static string Body(int route) => route == 3 ? "<List><Item>éΩ</Item></List>" : "<String>éΩ</String>";

    private static byte[] Wire(int order, string xml)
    {
        // Literal signatures and independent code-unit packing, never Encoding.GetPreamble.
        byte[][] signatures = [[0xff, 0xfe], [0xfe, 0xff], [0xff, 0xfe, 0x00, 0x00], [0x00, 0x00, 0xfe, 0xff]];
        var bytes = new List<byte>(signatures[order]);
        foreach (char c in xml)
        {
            int width = order < 2 ? 2 : 4;
            for (int i = 0; i < width; i++)
                bytes.Add((byte)((uint)c >> (8 * (order % 2 == 0 ? i : width - i - 1))));
        }
        return bytes.ToArray();
    }

    private static void AssertHistoricalOutcome(byte[] bytes, int fragment, int route, string? expected, Exception? nativeError)
    {
        using var input = new Fragmented(bytes, fragment, false);
        string? value = null;
        var actual = Xunit.Record.Exception(() => value = ReadHistorical(route, input));
        if (nativeError is null)
        {
            Assert.Null(actual);
            Assert.Equal(expected, value);
        }
        else
        {
            Assert.NotNull(actual);
            Assert.Equal(nativeError.GetType(), actual.GetType());
            Assert.Equal(nativeError.Message, actual.Message);
        }
        Assert.False(input.Closed);
    }

    // DIRECT historical reader only: fresh borrowed synchronous input at each call site.
    // Scalar/list cursor checks are not an old serializer binder or async-pipeline clone.
    private static string ReadHistorical(int route, Stream input)
    {
        using var reader = HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions());
        reader.MoveToContent();
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal(route == 3 ? "List" : "String", reader.LocalName);
        Assert.Equal("", reader.NamespaceURI);
        if (route == 3)
        {
            reader.ReadStartElement("List");
            reader.MoveToContent();
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("Item", reader.LocalName);
            Assert.Equal("", reader.NamespaceURI);
        }
        string value = reader.ReadElementContentAsString();
        if (route == 3) reader.ReadEndElement();
        Assert.False(reader.Read());
        Assert.True(reader.EOF);
        return value;
    }

    private static async Task<string?> Read(int route, Stream input)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var options = new XmlSerializerOptions();
        if (route == 0)
        {
            using var reader = options.CreateReader(input);
            reader.MoveToContent();
            string value = reader.ReadElementContentAsString();
            Assert.False(reader.Read());
            return value;
        }
        if (route == 1) return XmlSerializer.Deserialize<string>(input, options);
        if (route == 2) return await XmlSerializer.DeserializeAsync<string>(input, options, deadline.Token);
        await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<string>(input, options, deadline.Token).GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        string? item = iterator.Current;
        Assert.False(await iterator.MoveNextAsync());
        return item;
    }

    private sealed class Fragmented(byte[] bytes, int fragment, bool asyncOnly) : Stream
    {
        private int offset;
        public int Reads, AsyncReads;
        public bool Closed;
        public override bool CanRead => !Closed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        private int Copy(Span<byte> target)
        {
            Reads++;
            int count = Math.Min(Math.Min(fragment, target.Length), bytes.Length - offset);
            bytes.AsSpan(offset, count).CopyTo(target);
            offset += count;
            return count;
        }
        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));
        public override int Read(Span<byte> buffer)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous fallback");
            return Copy(buffer);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            AsyncReads++;
            return ValueTask.FromResult(Copy(buffer.Span));
        }
        public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(start, count), token).AsTask();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    }
}
