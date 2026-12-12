using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml.Json;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed class StreamingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_byte_boundary_preserves_tokens_in_both_directions(bool schema)
    {
        var map = schema ? XmlJsonTranscoder.FromContext<Order>(WireContext.Default) : new XmlJsonTranscoder();
        string xml = schema ? SchemaTests.Input : "<r x='&#x1F603;'>a😀<![CDATA[é]]><p>a&amp;b</p> end</r>";
        string json = Wire.ToJson(map, xml);
        byte[] input = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(json);
        byte[] restored = Encoding.UTF8.GetBytes(Wire.ToXml(map, json));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        for (int split = 1; split < input.Length; split++)
            Assert.Equal(expected, await Transcode(map, input, split, true, timeout.Token));
        for (int split = 1; split < expected.Length; split++)
            Assert.Equal(restored, await Transcode(map, expected, split, false, timeout.Token));
    }

    [Fact]
    public async Task A_token_larger_than_the_pipe_pause_threshold_makes_progress()
    {
        var map = new XmlJsonTranscoder();
        string xml = "<r>" + new string('x', 140_000) + " &amp; é</r>";
        byte[] original = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, xml));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Assert.Equal(expected, await Transcode(map, original, 71_000, true, timeout.Token));
        Assert.Equal(original, await Transcode(map, expected, 71_000, false, timeout.Token));
    }

    [Fact]
    public async Task Results_are_available_while_source_is_open_and_backpressure_can_be_canceled()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        var input = new Pipe();
        var output = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var canceled = new CancellationTokenSource();
        Task pump = map.XmlToJsonAsync(input.Reader, output.Writer, canceled.Token);
        await input.Writer.WriteAsync("<r:Order xmlns:r='urn:order'><Tag>1</Tag>"u8.ToArray(), timeout.Token);
        ReadResult first = await output.Reader.ReadAsync(timeout.Token);
        Assert.Contains("\"Tag\":[1", Encoding.UTF8.GetString(first.Buffer.ToArray()), StringComparison.Ordinal);
        Assert.False(pump.IsCompleted);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump.WaitAsync(timeout.Token));
        output.Reader.AdvanceTo(first.Buffer.End);
        await input.Writer.CompleteAsync();
        await input.Reader.CompleteAsync();
        await output.Writer.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Streams_remain_usable_after_one_byte_reads()
    {
        var map = new XmlJsonTranscoder();
        byte[] input = "<r a='q'>😀&amp;x</r>"u8.ToArray();
        await using var xml = new FragmentStream(input);
        await using var json = new MemoryStream();
        await map.XmlToJsonAsync(xml, json);
        Assert.True(xml.CanRead);
        Assert.True(json.CanWrite);
        await using var next = new FragmentStream(json.ToArray());
        await using var result = new MemoryStream();
        await map.JsonToXmlAsync(next, result);
        Assert.True(next.CanRead);
        Assert.True(result.CanWrite);
        Assert.Equal("<r a=\"q\">😀&amp;x</r>", Encoding.UTF8.GetString(result.ToArray()));
    }

    [Fact]
    public async Task One_mapping_supports_concurrent_conversions_without_shared_state()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        byte[] input = Encoding.UTF8.GetBytes(SchemaTests.Input);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, SchemaTests.Input));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Task.WhenAll(Enumerable.Range(1, 24).Select(async split =>
            Assert.Equal(expected, await Transcode(map, input, split, true, timeout.Token))));
    }

    [Fact]
    public async Task Resource_limits_apply_before_and_across_stream_boundaries()
    {
        var shallow = new XmlJsonTranscoder(new() { MaxDepth = 1 });
        Assert.Throws<InvalidOperationException>(() => Wire.ToJson(shallow, "<x><y/></x>"));
        Assert.Throws<InvalidOperationException>(() => Wire.ToXml(shallow, """{"x":{"y":1}}"""));
        var small = new XmlJsonTranscoder(new() { MaxTokenBytes = 20 });
        await using var input = new FragmentStream(Encoding.UTF8.GetBytes("<r>" + new string('x', 50) + "</r>"));
        await using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => small.XmlToJsonAsync(input, output));
        var limited = new XmlJsonTranscoder(new() { MaxDocumentBytes = 16 });
        await using var json = new FragmentStream("""{"r":"12345678901234567890"}"""u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => limited.JsonToXmlAsync(json, output));
    }

    private static async Task<byte[]> Transcode(XmlJsonTranscoder map, byte[] bytes, int split, bool fromXml,
        CancellationToken cancellationToken)
    {
        var options = new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1, useSynchronizationContext: false);
        var input = new Pipe(options);
        var output = new Pipe(options);
        await using var destination = new MemoryStream();
        Task drain = output.Reader.CopyToAsync(destination, cancellationToken);
        Task pump = fromXml
            ? map.XmlToJsonAsync(input.Reader, output.Writer, cancellationToken)
            : map.JsonToXmlAsync(input.Reader, output.Writer, cancellationToken);
        Task producer = Produce();
        try
        {
            await pump;
        }
        finally
        {
            await input.Reader.CompleteAsync();
            await output.Writer.CompleteAsync();
            await Task.WhenAll(drain, producer);
            await output.Reader.CompleteAsync();
        }
        return destination.ToArray();

        async Task Produce()
        {
            await input.Writer.WriteAsync(bytes.AsMemory(0, split), cancellationToken);
            await input.Writer.WriteAsync(bytes.AsMemory(split), cancellationToken);
            await input.Writer.CompleteAsync();
        }
    }

    private sealed class FragmentStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
}
