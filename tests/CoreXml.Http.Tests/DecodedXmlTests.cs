using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using Xunit;

namespace CoreXml.Http.Tests;

public sealed class DecodedXmlTests
{
    [Theory]
    [InlineData("US-ASCII", true)]
    [InlineData("ascii", true)]
    [InlineData("ISO-8859-1", false)]
    [InlineData("latin1", false)]
    public async Task Built_in_labels_keep_strict_input_and_bom_precedence(string charset, bool ascii)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(Order("René"));
        using var content = Content(new FragmentedStream(bytes, 1), charset);
        if (ascii)
        {
            var ex = await Assert.ThrowsAsync<DecoderFallbackException>(
                () => content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default));
            Assert.Equal(Array.IndexOf(bytes, (byte)0xE9), ex.Index);
        }
        else
        {
            Assert.Equal("René", (await content.ReadFromXmlAsync<HttpOrderDto>())?.Customer);
        }

        byte[] utf8 = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Order("René €"))];
        using var labelled = Content(new FragmentedStream(utf8, 2), charset);
        Assert.Equal("René €", (await labelled.ReadFromXmlAsync<HttpOrderDto>())?.Customer);
    }

    [Theory]
    [InlineData("utf-16", true, true)]
    [InlineData("utf-16", false, false)]
    [InlineData("utf-16le", false, true)]
    [InlineData("utf-16be", true, false)]
    public async Task Split_bom_and_surrogate_reach_each_object_overload(string charset, bool bigEndian, bool bom)
    {
        var encoding = new UnicodeEncoding(bigEndian, bom, throwOnInvalidBytes: true);
        const string Customer = "Müller 医療 🏥";
        byte[] payload = [.. encoding.GetPreamble(), .. encoding.GetBytes(Order(Customer))];
        for (int route = 0; route < 4; route++)
        {
            var stream = new FragmentedStream(payload, 1);
            using var content = Content(stream, charset);
            content.Headers.ContentLength = route == 0 ? 1 : long.MaxValue;
            HttpOrderDto? model = route switch
            {
                0 => await content.ReadFromXmlAsync<HttpOrderDto>(),
                1 => (HttpOrderDto?)await content.ReadFromXmlAsync(typeof(HttpOrderDto)),
                2 => await content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default),
                _ => (HttpOrderDto?)await content.ReadFromXmlAsync(typeof(HttpOrderDto), HttpXmlTestContext.Default)
            };
            Assert.Equal(Customer, model?.Customer);
            Assert.Equal("17", model?.Id);
            Assert.True(stream.Eof);
            Assert.True(stream.Disposed);
        }
    }

    [Theory]
    [InlineData("iso-8859-1", "Café", 997)]
    [InlineData("windows-1252", "€ – Hôtel", 17)]
    [InlineData("utf-16be", "漢字🏥", 4095)]
    [InlineData("utf-16le", "漢字🏥", 8191)]
    public async Task Grow_decoded_text_without_truncation_or_stale_content(string charset, string label, int size)
    {
        var encoding = charset is "windows-1252"
            ? CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!
            : Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        foreach (int count in new[] { 65_537, 3 })
        {
            string customer = new string('x', count) + label;
            byte[] xml = encoding.GetBytes("<?xml version='1.0' encoding='" + charset + "'?>" + Order(customer));
            var stream = new FragmentedStream(xml, size);
            using var content = Content(stream, charset);
            HttpOrderDto? result = await content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
            Assert.Equal(customer, result?.Customer);
            Assert.True(stream.Disposed);
        }
    }

    [Theory]
    [InlineData("utf-16be", "utf-16be", "🏥ö")]
    [InlineData("utf-16le", "utf-16", "🐱漢")]
    [InlineData("iso-8859-1", "iso-8859-1", "Café")]
    [InlineData("iso-8859-1", "L1", "Café")]
    [InlineData("iso-8859-1", "utf-8", "Café")]
    public async Task Enumeration_honors_the_transport_and_reads_to_eof_on_completion(
        string charset, string declaration, string item)
    {
        var encoding = Encoding.GetEncoding(charset);
        string prefix = $"<?xml version='1.0' encoding = \"{declaration}\"?><List><Item>";
        // Cross UTF-8 output boundaries with a declaration left intact for parsing.
        const string Suffix = "</Item><Item>tail</Item></List>";
        string expected = new string('x', 32_768 - prefix.Length - item.Length - Suffix.Length) + item;
        var stream = new FragmentedStream(encoding.GetBytes(prefix + expected + Suffix), 509);
        using var content = Content(stream, charset);
        await using var items = content.ReadFromXmlAsAsyncEnumerable<string>().GetAsyncEnumerator();
        Assert.Equal(0, stream.ReadCount);
        Assert.True(await items.MoveNextAsync());
        Assert.False(stream.Eof);
        Assert.False(stream.Disposed);
        Assert.Equal(expected, items.Current);
        Assert.True(await items.MoveNextAsync());
        Assert.Equal("tail", items.Current);
        Assert.False(await items.MoveNextAsync());
        Assert.True(stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task Explicit_endian_utf16_transport_charset_rejects_conflicting_utf8_bom(string charset)
    {
        byte[] utf8WithBom = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Order("Alice"))];
        using var content = Content(new FragmentedStream(utf8WithBom, 2), charset);
        await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
    }

    [Theory]
    [InlineData("utf-16", true)]
    [InlineData("utf-16le", false)]
    [InlineData("utf-16be", false)]
    [InlineData("us-ascii", false)]
    public async Task Strict_decoder_failure_in_a_later_block_is_reported_after_an_early_item(string charset, bool bom)
    {
        Encoding encoding = Encoding.GetEncoding(charset);
        byte[] prefix = bom ? encoding.GetPreamble() : [];
        byte[] body = encoding.GetBytes("<List><Item>1</Item><Item>2</Item></List>");
        byte[] tail = charset switch
        {
            "us-ascii" => [0xFF],
            "utf-16be" => [0xD8, 0x00],
            "utf-16le" => [0x00, 0xD8],
            _ => [0x7B]
        };
        var stream = new FragmentedStream([.. prefix, .. body, .. tail], 1);
        using var content = Content(stream, charset);
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>().GetAsyncEnumerator();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal(1, items.Current);
        Assert.False(stream.Eof);
        await Assert.ThrowsAsync<DecoderFallbackException>(async () =>
        {
            while (await items.MoveNextAsync()) Assert.Equal(2, items.Current);
        });
        Assert.Equal(charset is not "us-ascii", stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("utf-16", 8191, 16384)]
    [InlineData("utf-16le", 8192, 4095)]
    [InlineData("utf-16be", 8193, 997)]
    [InlineData("us-ascii", 16385, 997)]
    public async Task Decoder_error_position_counts_bytes_after_the_preamble(string charset, int count, int chunk)
    {
        Encoding encoding = Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] preamble = charset is "utf-16" ? [0xFF, 0xFE] : [];
        byte[] tail = charset switch
        {
            "us-ascii" => [0xFF],
            "utf-16be" => [0xD8, 0],
            _ => [0, 0xD8]
        };
        // Keep the prefix well-formed until the invalid sequence.
        string prefix = Order("ok").PadRight(count);
        byte[] payload = [.. encoding.GetBytes(prefix), .. tail];
        var expected = Assert.Throws<DecoderFallbackException>(() => encoding.GetString(payload));
        var stream = new FragmentedStream([.. preamble, .. payload], chunk);
        using var content = Content(stream, charset);
        var actual = await Assert.ThrowsAsync<DecoderFallbackException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        Assert.Equal(expected.Index, actual.Index);
        Assert.Equal(expected.BytesUnknown, actual.BytesUnknown);
        Assert.Equal(charset is not "us-ascii", stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Xml_quota_errors_still_dispose_the_source(bool enumerate)
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 31 };
        string xml = enumerate ? "<List><Item>" + new string('x', 2048) + "</Item></List>" : Order("Joséphine");
        var stream = new FragmentedStream(Encoding.Latin1.GetBytes(xml), 31);
        using var content = Content(stream, "iso-8859-1");
        if (enumerate)
        {
            await using var items = content.ReadFromXmlAsAsyncEnumerable<string>(options).GetAsyncEnumerator();
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await items.MoveNextAsync());
        }
        else
        {
            await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>(options));
        }
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Opposite_endian_bom_is_rejected_even_when_fragmented()
    {
        var stream = new FragmentedStream([0xFE, 0xFF, 0x00, 0x3C], 1);
        using var content = Content(stream, "utf-16le");
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>().GetAsyncEnumerator();
        var error = await Assert.ThrowsAsync<XmlProcessingException>(async () => await items.MoveNextAsync());
        Assert.Contains("BOM conflicts", error.Message, StringComparison.Ordinal);
        Assert.False(stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task First_failure_wins_without_draining_an_invalid_transport()
    {
        var failure = new IOException("synthetic read failure");
        var stream = new FragmentedStream([0xFF, 0x30, 0x31, 0x32], 2) { Failure = failure };
        using var content = Content(stream, "us-ascii");
        var error = await Assert.ThrowsAsync<DecoderFallbackException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        Assert.Equal(0, error.Index);
        Assert.False(stream.Eof);
        Assert.True(stream.Disposed);
        var valid = new FragmentedStream(Encoding.ASCII.GetBytes(Order("ok")), 2) { Failure = failure };
        using var later = Content(valid, "us-ascii");
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => later.ReadFromXmlAsync<HttpOrderDto>()));
        Assert.True(valid.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_while_suspended_is_honored_from_either_token(bool cancelEnumeration)
    {
        using var method = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var stream = new FragmentedStream(Encoding.Unicode.GetBytes("<List><Item>1</Item></List>"), 3)
        {
            CancelDuringRead = cancelEnumeration ? enumeration : method
        };
        using var content = Content(stream, "utf-16le");
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>(cancellationToken: method.Token)
            .GetAsyncEnumerator(enumeration.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await items.MoveNextAsync());
        Assert.False(stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("utf-8", false)]
    [InlineData("iso-8859-1", true)]
    [InlineData("iso-8859-1", false)]
    public async Task Either_token_can_cancel_after_the_first_item(string charset, bool cancelEnumeration)
    {
        using var method = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var stream = new FragmentedStream("<List><Item>1</Item><Item>2</Item></List>"u8.ToArray(), 7);
        using var content = Content(stream, charset);
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>(cancellationToken: method.Token)
            .GetAsyncEnumerator(enumeration.Token);
        Assert.True(await items.MoveNextAsync());
        Assert.Equal(1, items.Current);
        await (cancelEnumeration ? enumeration : method).CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await items.MoveNextAsync());
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Early_disposal_releases_input_and_does_not_validate_remaining_xml()
    {
        var stream = new FragmentedStream(Encoding.Latin1.GetBytes("<List><Item>1</Item><Item>broken</Item></List>"), 7);
        using var content = Content(stream, "iso-8859-1");
        await using (var items = content.ReadFromXmlAsAsyncEnumerable<int>().GetAsyncEnumerator())
        {
            Assert.True(await items.MoveNextAsync());
            Assert.False(stream.Eof);
            Assert.Equal(1, items.Current);
        }
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("iso-8859-1", 1201)]
    [InlineData("windows-1252", 1200)]
    [InlineData("cp1252", 65001)]
    [InlineData("us-ascii", 65001)]
    [InlineData("us-ascii", 1201)]
    [InlineData("utf-16", 65001)]
    public async Task A_fragmented_transport_BOM_precedes_the_MIME_charset(string charset, int codePage)
    {
        var encoding = Encoding.GetEncoding(codePage);
        const string Customer = "Hôpital – 漢字 🏥";
        byte[] Encode(string body) => [.. encoding.GetPreamble(),
            .. encoding.GetBytes("<?xml version='1.0' encoding='us-ascii'?>" + body)];
        byte[] data = Encode(Order(Customer));
        for (int route = 0; route < 4; route++)
        {
            var source = new FragmentedStream(data, 1);
            using var content = Content(source, charset);
            HttpOrderDto? order = route switch
            {
                0 => await content.ReadFromXmlAsync<HttpOrderDto>(),
                1 => (HttpOrderDto?)await content.ReadFromXmlAsync(typeof(HttpOrderDto)),
                2 => await content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default),
                _ => (HttpOrderDto?)await content.ReadFromXmlAsync(typeof(HttpOrderDto), HttpXmlTestContext.Default)
            };
            Assert.Equal(Customer, order?.Customer);
            Assert.True(source.Eof);
            Assert.True(source.Disposed);
        }

        var list = new FragmentedStream(Encode($"<List><Item>{Customer}</Item></List>"), 1);
        using var items = Content(list, charset);
        var values = new List<string?>();
        await foreach (var item in items.ReadFromXmlAsAsyncEnumerable<string>()) values.Add(item);
        Assert.Equal(Customer, Assert.Single(values));
        Assert.True(list.Eof);
        Assert.True(list.Disposed);
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("windows-1252")]
    [InlineData("utf-16")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("us-ascii")]
    public async Task First_item_precedes_most_of_an_unknown_length_body_and_early_disposal_stops_reads(string charset)
    {
        string value = charset is "windows-1252" ? "€" : "first";
        string xml = "<List><Item>" + value + "</Item><Item>" + new string('x', 100_000) + "</Item></List>";
        var codec = charset is "windows-1252" ? CodePagesEncodingProvider.Instance.GetEncoding(1252)! : Encoding.GetEncoding(charset);
        byte[] wire = charset is "utf-16" ? [.. codec.GetPreamble(), .. codec.GetBytes(xml)] : codec.GetBytes(xml);
        var source = new FragmentedStream(wire, 997);
        using var content = Content(source, charset);
        int consumed;
        await using (var iterator = content.ReadFromXmlAsAsyncEnumerable<string>().GetAsyncEnumerator())
        {
            Assert.True(await iterator.MoveNextAsync());
            Assert.Equal(value, iterator.Current);
            consumed = source.BytesRead;
            Assert.InRange(consumed, 1, 4096);
        }
        Assert.True(source.Disposed);
        Assert.Equal(consumed, source.BytesRead);
    }

    [Theory]
    [InlineData("windows-1252", "€–")]
    [InlineData("Cp1252", "€–")]
    [InlineData("iso-8859-1", "\u0080\u0096")]
    public async Task Code_page_aliases_preserve_literal_windows_bytes_without_global_registration(string charset, string expected)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(Order("\u0080\u0096"));
        var source = new FragmentedStream(bytes, 1);
        using var content = Content(source, charset);
        Assert.Equal(expected, (await content.ReadFromXmlAsync<HttpOrderDto>())?.Customer);
        foreach (bool generated in new[] { true, false })
        foreach (bool asynchronous in new[] { true, false })
        {
            var dto = new HttpOrderDto { Customer = expected };
            var header = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
            using var output = generated ? XmlContent.Create(dto, HttpXmlTestContext.Default, header) : XmlContent.Create(dto, header);
            using var wire = new MemoryStream();
            if (asynchronous) await output.CopyToAsync(wire);
            else output.CopyTo(wire, null, CancellationToken.None);
            Assert.True(wire.ToArray().AsSpan().IndexOf(new byte[] { 0x80, 0x96 }) >= 0);
        }
    }

    [Theory]
    [InlineData("us-ascii", "é")]
    [InlineData("iso-8859-1", "€")]
    [InlineData("windows-1252", "漢")]
    [InlineData("cp1252", "🏥")]
    public async Task Unrepresentable_text_and_attributes_fail_strict_output(string charset, string value)
    {
        foreach (bool attribute in new[] { false, true })
        foreach (bool generated in new[] { true, false })
        foreach (bool asynchronous in new[] { true, false })
        {
            var dto = attribute ? new HttpOrderDto { Id = value } : new HttpOrderDto { Customer = value };
            var header = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
            using var output = generated ? XmlContent.Create(dto, HttpXmlTestContext.Default, header) : XmlContent.Create(dto, header);
            using var wire = new MemoryStream();
            if (asynchronous) await Assert.ThrowsAsync<EncoderFallbackException>(() => output.CopyToAsync(wire));
            else Assert.Throws<EncoderFallbackException>(() => output.CopyTo(wire, null, CancellationToken.None));
            Assert.True(wire.CanWrite);
        }
    }

    [Fact]
    public async Task Transcoding_cannot_bypass_async_profile_or_declaration_validation()
    {
        using var disallowed = Content(new FragmentedStream(Encoding.Latin1.GetBytes(Order("ok")), 1), "latin1");
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            disallowed.ReadFromXmlAsync<HttpOrderDto>(new XmlSerializerOptions { AllowDtd = true }));
        using var invalid = Content(new FragmentedStream(Encoding.Latin1.GetBytes(
            "<?xml version='1.0' encoding='x space'?>" + Order("ok")), 1), "latin1");
        await Assert.ThrowsAsync<XmlProcessingException>(() => invalid.ReadFromXmlAsync<HttpOrderDto>());
    }


    [Theory]
    [InlineData("latin1")]
    [InlineData("windows-1252")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task Explicit_UTF8_cannot_be_reinterpreted_by_BOMless_XML_streams(string declaration)
    {
        bool utf16 = declaration.StartsWith("utf-16", StringComparison.Ordinal);
        Encoding codec = utf16 ? Encoding.GetEncoding(declaration) : Encoding.Latin1;
        string prefix = $"<?xml version='1.0' encoding='{declaration}'?>";
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        var context = new HttpXmlTestContext(new XmlSerializerOptions(options));
        string order = prefix + Order("Café");
        foreach (bool known in new[] { true, false })
        {
            HttpContent Input(string? label, byte[] bytes)
            {
                HttpContent content = known ? new ByteArrayContent(bytes) : new StreamContent(new FragmentedStream(bytes, 1));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = label };
                return content;
            }

            // Without a MIME label the XML profile is authoritative.
            using var unlabelled = Input(null, codec.GetBytes(order));
            Assert.Equal("Café", (await unlabelled.ReadFromXmlAsync<HttpOrderDto>(options))?.Customer);

            using var wrong = Input("UTF-8", codec.GetBytes(order));
            await Assert.ThrowsAsync<XmlProcessingException>(() => wrong.ReadFromXmlAsync<HttpOrderDto>(context));
            using var alternate = Input("utf8", codec.GetBytes(order));
            await Assert.ThrowsAsync<XmlProcessingException>(() => alternate.ReadFromXmlAsync(typeof(HttpOrderDto), options));
            if (!utf16)
            {
                // Valid UTF-8 must never silently turn Café into mojibake.
                using var conflict = Input("utf-8", Encoding.UTF8.GetBytes(order));
                await Assert.ThrowsAsync<XmlProcessingException>(() => conflict.ReadFromXmlAsync<HttpOrderDto>(options));
            }

            using var scalar = Input("utf-8", codec.GetBytes(prefix + "<String>Café</String>"));
            await Assert.ThrowsAsync<XmlProcessingException>(() => scalar.ReadFromXmlAsync<string>(options));
            using var list = Input("utf8", codec.GetBytes(prefix + "<List><Item>Café</Item></List>"));
            await using var items = list.ReadFromXmlAsAsyncEnumerable<string>(options).GetAsyncEnumerator();
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await items.MoveNextAsync());

            using var matching = Input("utf-8", Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='UTF-8'?>" + Order("Café")));
            Assert.Equal("Café", (await matching.ReadFromXmlAsync<HttpOrderDto>(context))?.Customer);
        }
    }

    [Fact]
    public async Task Concurrent_explicit_UTF8_reads_do_not_share_content_and_preserve_a_UTF16_BOM()
    {
        await Task.WhenAll(Enumerable.Range(0, 32).Select(async index =>
        {
            string text = "Café" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string xml = Order(text);
            byte[] wire = (index & 1) == 0 ? Encoding.UTF8.GetBytes(xml) :
                [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(xml)];
            var source = new FragmentedStream(wire, 1);
            using var content = Content(source, "utf-8");
            Assert.Equal(text, (await content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default))?.Customer);
            Assert.True(source.Disposed);
        }));
    }


    private static string Order(string customer) =>
        $"<HttpOrder xmlns='urn:stx:http:v1' id='17'><Customer>{customer}</Customer></HttpOrder>";

    private static StreamContent Content(Stream source, string charset)
    {
        var content = new StreamContent(source);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
        return content;
    }

    private sealed class FragmentedStream(byte[] bytes, int chunkSize) : Stream
    {
        private int _position;
        internal int BytesRead => _position;
        internal int ReadCount { get; private set; }
        internal bool Eof { get; private set; }
        internal bool Disposed { get; private set; }
        internal IOException? Failure { get; init; }
        internal CancellationTokenSource? CancelDuringRead { get; init; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            ReadCount++;
            if (ReadCount <= 2)
            {
                await Task.Yield();
                if (ReadCount == 2 && CancelDuringRead is not null)
                    await CancelDuringRead.CancelAsync().ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (_position == bytes.Length)
            {
                if (Failure is not null) throw Failure;
                Eof = true;
                return 0;
            }
            int length = Math.Min(chunkSize, Math.Min(buffer.Length, bytes.Length - _position));
            bytes.AsMemory(_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
