using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Http.Tests;

public sealed class DecodedXmlTests
{
    [TestCase("US-ASCII",true)]
    [TestCase("ascii",true)]
    [TestCase("ISO-8859-1",false)]
    [TestCase("latin1",false)]
    public async Task Built_in_labels_keep_strict_input_and_bom_precedence(string charset, bool ascii)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(Order("René"));
        using var content = Content(new FragmentedStream(bytes, 1), charset);
        if (ascii)
        {
            var ex = await Assert.ThrowsAsync<DecoderFallbackException>(
                () => content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default));
            ex.Index.ShouldBe(Array.IndexOf(bytes, (byte)0xE9));
        }
        else
        {
            ((await content.ReadFromXmlAsync<HttpOrderDto>())?.Customer).ShouldBe("René");
        }

        byte[] utf8 = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Order("René €"))];
        using var labelled = Content(new FragmentedStream(utf8, 2), charset);
        ((await labelled.ReadFromXmlAsync<HttpOrderDto>())?.Customer).ShouldBe("René €");
    }
    [TestCase("utf-16",true,true)]
    [TestCase("utf-16",false,false)]
    [TestCase("utf-16le",false,true)]
    [TestCase("utf-16be",true,false)]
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
            (model?.Customer).ShouldBe(Customer);
            (model?.Id).ShouldBe("17");
            stream.Eof.ShouldBeTrue();
            stream.Disposed.ShouldBeTrue();
        }
    }
    [TestCase("iso-8859-1","Café",997)]
    [TestCase("windows-1252","€ – Hôtel",17)]
    [TestCase("utf-16be","漢字🏥",4095)]
    [TestCase("utf-16le","漢字🏥",8191)]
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
            (result?.Customer).ShouldBe(customer);
            stream.Disposed.ShouldBeTrue();
        }
    }
    [TestCase("utf-16be","utf-16be","🏥ö")]
    [TestCase("utf-16le","utf-16","🐱漢")]
    [TestCase("iso-8859-1","iso-8859-1","Café")]
    [TestCase("iso-8859-1","L1","Café")]
    [TestCase("iso-8859-1","utf-8","Café")]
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
        stream.ReadCount.ShouldBe(0);
        (await items.MoveNextAsync()).ShouldBeTrue();
        stream.Eof.ShouldBeFalse();
        stream.Disposed.ShouldBeFalse();
        items.Current.ShouldBe(expected);
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.ShouldBe("tail");
        (await items.MoveNextAsync()).ShouldBeFalse();
        stream.Eof.ShouldBeTrue();
        stream.Disposed.ShouldBeTrue();
    }
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
    public async Task Explicit_endian_utf16_transport_charset_rejects_conflicting_utf8_bom(string charset)
    {
        byte[] utf8WithBom = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Order("Alice"))];
        using var content = Content(new FragmentedStream(utf8WithBom, 2), charset);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
    }
    [TestCase("utf-16",true)]
    [TestCase("utf-16le",false)]
    [TestCase("utf-16be",false)]
    [TestCase("us-ascii",false)]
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
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.ShouldBe(1);
        stream.Eof.ShouldBeFalse();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(async () =>
        {
            while (await items.MoveNextAsync()) items.Current.ShouldBe(2);
        });
        stream.Eof.ShouldBe(charset is not "us-ascii");
        stream.Disposed.ShouldBeTrue();
    }
    [TestCase("utf-16",8191,16384)]
    [TestCase("utf-16le",8192,4095)]
    [TestCase("utf-16be",8193,997)]
    [TestCase("us-ascii",16385,997)]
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
        var expected = ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() => encoding.GetString(payload));
        var stream = new FragmentedStream([.. preamble, .. payload], chunk);
        using var content = Content(stream, charset);
        var actual = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        actual.Index.ShouldBe(expected.Index);
        actual.BytesUnknown.ShouldBe(expected.BytesUnknown);
        stream.Eof.ShouldBe(charset is not "us-ascii");
        stream.Disposed.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Xml_quota_errors_still_dispose_the_source(bool enumerate)
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 31 };
        string xml = enumerate ? "<List><Item>" + new string('x', 2048) + "</Item></List>" : Order("Joséphine");
        var stream = new FragmentedStream(Encoding.Latin1.GetBytes(xml), 31);
        using var content = Content(stream, "iso-8859-1");
        if (enumerate)
        {
            await using var items = content.ReadFromXmlAsAsyncEnumerable<string>(options).GetAsyncEnumerator();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await items.MoveNextAsync());
        }
        else
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>(options));
        }
        stream.Disposed.ShouldBeTrue();
    }

    [Test]
    public async Task Opposite_endian_bom_is_rejected_even_when_fragmented()
    {
        var stream = new FragmentedStream([0xFE, 0xFF, 0x00, 0x3C], 1);
        using var content = Content(stream, "utf-16le");
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>().GetAsyncEnumerator();
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await items.MoveNextAsync());
        error.Message.ShouldContain("BOM conflicts",Case.Sensitive);
        stream.Eof.ShouldBeFalse();
        stream.Disposed.ShouldBeTrue();
    }

    [Test]
    public async Task First_failure_wins_without_draining_an_invalid_transport()
    {
        var failure = new IOException("synthetic read failure");
        var stream = new FragmentedStream([0xFF, 0x30, 0x31, 0x32], 2) { Failure = failure };
        using var content = Content(stream, "us-ascii");
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        error.Index.ShouldBe(0);
        stream.Eof.ShouldBeFalse();
        stream.Disposed.ShouldBeTrue();
        var valid = new FragmentedStream(Encoding.ASCII.GetBytes(Order("ok")), 2) { Failure = failure };
        using var later = Content(valid, "us-ascii");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => later.ReadFromXmlAsync<HttpOrderDto>())).ShouldBeSameAs(failure);
        valid.Disposed.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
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
        await Should.ThrowAsync<OperationCanceledException>(async () => await items.MoveNextAsync());
        stream.Eof.ShouldBeFalse();
        stream.Disposed.ShouldBeTrue();
    }
    [TestCase("utf-8",true)]
    [TestCase("utf-8",false)]
    [TestCase("iso-8859-1",true)]
    [TestCase("iso-8859-1",false)]
    public async Task Either_token_can_cancel_after_the_first_item(string charset, bool cancelEnumeration)
    {
        using var method = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var stream = new FragmentedStream("<List><Item>1</Item><Item>2</Item></List>"u8.ToArray(), 7);
        using var content = Content(stream, charset);
        await using var items = content.ReadFromXmlAsAsyncEnumerable<int>(cancellationToken: method.Token)
            .GetAsyncEnumerator(enumeration.Token);
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.ShouldBe(1);
        await (cancelEnumeration ? enumeration : method).CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () => await items.MoveNextAsync());
        stream.Disposed.ShouldBeTrue();
    }

    [Test]
    public async Task Early_disposal_releases_input_and_does_not_validate_remaining_xml()
    {
        var stream = new FragmentedStream(Encoding.Latin1.GetBytes("<List><Item>1</Item><Item>broken</Item></List>"), 7);
        using var content = Content(stream, "iso-8859-1");
        await using (var items = content.ReadFromXmlAsAsyncEnumerable<int>().GetAsyncEnumerator())
        {
            (await items.MoveNextAsync()).ShouldBeTrue();
            stream.Eof.ShouldBeFalse();
            items.Current.ShouldBe(1);
        }
        stream.Disposed.ShouldBeTrue();
    }
    [TestCase("iso-8859-1",1201)]
    [TestCase("windows-1252",1200)]
    [TestCase("cp1252",65001)]
    [TestCase("us-ascii",65001)]
    [TestCase("us-ascii",1201)]
    [TestCase("utf-16",65001)]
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
            (order?.Customer).ShouldBe(Customer);
            source.Eof.ShouldBeTrue();
            source.Disposed.ShouldBeTrue();
        }

        var list = new FragmentedStream(Encode($"<List><Item>{Customer}</Item></List>"), 1);
        using var items = Content(list, charset);
        var values = new List<string?>();
        await foreach (var item in items.ReadFromXmlAsAsyncEnumerable<string>()) values.Add(item);
        values.ShouldHaveSingleItem().ShouldBe(Customer);
        list.Eof.ShouldBeTrue();
        list.Disposed.ShouldBeTrue();
    }
    [TestCase("iso-8859-1")]
    [TestCase("windows-1252")]
    [TestCase("utf-16")]
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
    [TestCase("us-ascii")]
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
            (await iterator.MoveNextAsync()).ShouldBeTrue();
            iterator.Current.ShouldBe(value);
            consumed = source.BytesRead;
            consumed.ShouldBeInRange(1,4096);
        }
        source.Disposed.ShouldBeTrue();
        source.BytesRead.ShouldBe(consumed);
    }
    [TestCase("windows-1252","€–")]
    [TestCase("Cp1252","€–")]
    [TestCase("iso-8859-1","\u0080\u0096")]
    public async Task Code_page_aliases_preserve_literal_windows_bytes_without_global_registration(string charset, string expected)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(Order("\u0080\u0096"));
        var source = new FragmentedStream(bytes, 1);
        using var content = Content(source, charset);
        ((await content.ReadFromXmlAsync<HttpOrderDto>())?.Customer).ShouldBe(expected);
        foreach (bool generated in new[] { true, false })
        foreach (bool asynchronous in new[] { true, false })
        {
            var dto = new HttpOrderDto { Customer = expected };
            var header = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
            using var output = generated ? XmlContent.Create(dto, HttpXmlTestContext.Default, header) : XmlContent.Create(dto, header);
            using var wire = new MemoryStream();
            if (asynchronous) await output.CopyToAsync(wire);
            else output.CopyTo(wire, null, CancellationToken.None);
            (wire.ToArray().AsSpan().IndexOf(new byte[] { 0x80, 0x96 }) >= 0).ShouldBeTrue();
        }
    }
    [TestCase("us-ascii","é")]
    [TestCase("iso-8859-1","€")]
    [TestCase("windows-1252","漢")]
    [TestCase("cp1252","🏥")]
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
            if (asynchronous) await ShouldlyTestExtensions.ShouldThrowExactAsync<EncoderFallbackException>(() => output.CopyToAsync(wire));
            else ShouldlyTestExtensions.ShouldThrowExact<EncoderFallbackException>(() => output.CopyTo(wire, null, CancellationToken.None));
            wire.CanWrite.ShouldBeTrue();
        }
    }

    [Test]
    public async Task Transcoding_cannot_bypass_async_profile_or_declaration_validation()
    {
        using var disallowed = Content(new FragmentedStream(Encoding.Latin1.GetBytes(Order("ok")), 1), "latin1");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() =>
            disallowed.ReadFromXmlAsync<HttpOrderDto>(new XmlSerializerOptions { AllowDtd = true }));
        using var invalid = Content(new FragmentedStream(Encoding.Latin1.GetBytes(
            "<?xml version='1.0' encoding='x space'?>" + Order("ok")), 1), "latin1");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => invalid.ReadFromXmlAsync<HttpOrderDto>());
    }
    [TestCase("latin1")]
    [TestCase("windows-1252")]
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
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
            ((await unlabelled.ReadFromXmlAsync<HttpOrderDto>(options))?.Customer).ShouldBe("Café");

            using var wrong = Input("UTF-8", codec.GetBytes(order));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => wrong.ReadFromXmlAsync<HttpOrderDto>(context));
            using var alternate = Input("utf8", codec.GetBytes(order));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => alternate.ReadFromXmlAsync(typeof(HttpOrderDto), options));
            if (!utf16)
            {
                // Valid UTF-8 must never silently turn Café into mojibake.
                using var conflict = Input("utf-8", Encoding.UTF8.GetBytes(order));
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => conflict.ReadFromXmlAsync<HttpOrderDto>(options));
            }

            using var scalar = Input("utf-8", codec.GetBytes(prefix + "<String>Café</String>"));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => scalar.ReadFromXmlAsync<string>(options));
            using var list = Input("utf8", codec.GetBytes(prefix + "<List><Item>Café</Item></List>"));
            await using var items = list.ReadFromXmlAsAsyncEnumerable<string>(options).GetAsyncEnumerator();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await items.MoveNextAsync());

            using var matching = Input("utf-8", Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='UTF-8'?>" + Order("Café")));
            ((await matching.ReadFromXmlAsync<HttpOrderDto>(context))?.Customer).ShouldBe("Café");
        }
    }

    [Test]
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
            ((await content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default))?.Customer).ShouldBe(text);
            source.Disposed.ShouldBeTrue();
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
