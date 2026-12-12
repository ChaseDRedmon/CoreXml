using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace System.Net.Http.Xml.Tests;

public sealed class DecodedXmlTests
{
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
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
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
    public async Task Enumeration_replays_the_declared_charset_and_checks_eof_before_first_item(
        string charset, string declaration, string item)
    {
        var encoding = Encoding.GetEncoding(charset);
        string prefix = $"<?xml version='1.0' encoding = \"{declaration}\"?><List><Item>";
        // Cross UTF-8 output boundaries and grow/shrink the declaration in an exactly filled rental.
        const string Suffix = "</Item><Item>tail</Item></List>";
        string expected = new string('x', 32_768 - prefix.Length - item.Length - Suffix.Length) + item;
        var stream = new FragmentedStream(encoding.GetBytes(prefix + expected + Suffix), 509);
        using var content = Content(stream, charset);
        await using var items = content.ReadFromXmlAsAsyncEnumerable<string>().GetAsyncEnumerator();
        Assert.Equal(0, stream.ReadCount);
        Assert.True(await items.MoveNextAsync());
        Assert.True(stream.Eof);
        Assert.False(stream.Disposed);
        Assert.Equal(expected, items.Current);
        Assert.True(await items.MoveNextAsync());
        Assert.Equal("tail", items.Current);
        Assert.False(await items.MoveNextAsync());
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData("utf-16", true)]
    [InlineData("utf-16le", false)]
    [InlineData("utf-16be", false)]
    [InlineData("us-ascii", false)]
    public async Task An_incomplete_or_invalid_tail_prevents_even_the_first_scalar(string charset, bool bom)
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
        await Assert.ThrowsAsync<DecoderFallbackException>(async () => await items.MoveNextAsync());
        Assert.True(stream.Eof);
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
        byte[] payload = [.. encoding.GetBytes(new string('x', count)), .. tail];
        var expected = Assert.Throws<DecoderFallbackException>(() => encoding.GetString(payload));
        var stream = new FragmentedStream([.. preamble, .. payload], chunk);
        using var content = Content(stream, charset);
        var actual = await Assert.ThrowsAsync<DecoderFallbackException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        Assert.Equal(expected.Index, actual.Index);
        Assert.Equal(expected.BytesUnknown, actual.BytesUnknown);
        Assert.True(stream.Eof);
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
        Assert.True(stream.Eof);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task A_late_transport_failure_still_precedes_an_earlier_invalid_byte()
    {
        var failure = new IOException("synthetic read failure");
        var stream = new FragmentedStream([0xFF, 0x30, 0x31, 0x32], 2) { Failure = failure };
        using var content = Content(stream, "us-ascii");
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => content.ReadFromXmlAsync<HttpOrderDto>()));
        Assert.True(stream.Disposed);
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
            Assert.True(stream.Eof);
            Assert.Equal(1, items.Current);
        }
        Assert.True(stream.Disposed);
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
