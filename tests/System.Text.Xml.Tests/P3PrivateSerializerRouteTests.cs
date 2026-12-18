using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P3PrivateSerializerRouteTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Eight_actual_private_synchronous_routes_preserve_wire_root_values_and_ownership(int route)
    {
        bool metadata = route % 4 >= 2;
        string root = metadata ? "explicit" : "route";
        string wire = "<" + root + "><Value>17</Value><Label>é&lt;&amp;😀</Label></" + root + ">";
        var options = new XmlSerializerOptions();
        var info = new XmlTypeInfo<Payload>("explicit", () => new(), [
            new XmlPropertyInfo("Value", typeof(int), o => ((Payload)o).Value, (o, v) => ((Payload)o).Value = (int)v!),
            new XmlPropertyInfo("Label", typeof(string), o => ((Payload)o).Label, (o, v) => ((Payload)o).Label = (string)v!)]);
        using var stream = route >= 4 ? new MemoryStream(Encoding.UTF8.GetBytes(wire), writable: false) : new MemoryStream();
        using var text = new BorrowedReader(wire);
        using var output = new BorrowedWriter();
        var value = new Payload { Value = 17, Label = "é<&😀" };
        object? result = null;
        switch (route)
        {
            case 0: S.Serialize(stream, value, typeof(Payload), options); break;
            case 1: using (var w = options.CreateCandidateWriter(output)) S.Serialize(w, value, typeof(Payload), options); break;
            case 2: S.Serialize(stream, value, options, info); break;
            case 3: using (var w = options.CreateCandidateWriter(output)) S.Serialize(w, value, options, info); break;
            case 4: result = S.Deserialize(stream, typeof(Payload), options); break;
            case 5: using (var r = options.CreateReader(text)) result = S.Deserialize(r, typeof(Payload), options); break;
            case 6: result = S.Deserialize(stream, options, info); break;
            case 7: using (var r = options.CreateReader(text)) result = S.Deserialize(r, options, info); break;
        }
        if (route < 4)
        {
            if (route % 2 == 0) Assert.Equal(Encoding.UTF8.GetBytes(wire), stream.ToArray());
            else Assert.Equal(wire, output.ToString());
        }
        else
        {
            var read = Assert.IsType<Payload>(result);
            Assert.Equal(17, read.Value);
            Assert.Equal("é<&😀", read.Label);
            if (route % 2 == 0) Assert.Equal(stream.Length, stream.Position);
            else Assert.Equal(-1, text.Peek());
        }
        Assert.True(options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => options.WriteIndented = true);
        Assert.True(stream.CanRead);
        Assert.False(text.Closed);
        Assert.False(output.Closed);
    }

    [Fact]
    public async Task Private_async_scalar_routes_use_real_awaited_reads_and_literal_values()
    {
        await Scalar("<?xml version='1.0'?><Int32>-17</Int32><!--tail-->", -17);
        await Scalar("<Boolean>true</Boolean>", true);
        await Scalar("<String>é&amp;<![CDATA[<😀>]]></String>", "é&<😀>");
        await Scalar<string>("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", null);
    }

    [Fact]
    public async Task Private_async_lists_keep_scalar_nil_empty_and_single_use_contracts()
    {
        await List<int?>("<List><Item>1</Item><Item xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/><Item>-3</Item></List><!--tail-->", [1, null, -3]);
        await List("<List><Item>true</Item><Item>false</Item></List>", new[] { true, false });
        await List<string>("<List><Item>a&amp;b</Item><Item></Item><Item xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></List>", ["a&b", "", null]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Private_async_admission_rejects_unsupported_contract_before_transport(bool list)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream("<route/>", gates);
        // P18.5 (6522cfad) enabled complex item types on DeserializeAsyncEnumerable<T>;
        // DTD-enabled options remain synchronously rejected before any transport read.
        var options = new XmlSerializerOptions { AllowDtd = true };
        if (list)
            Assert.Throws<NotSupportedException>(() => S.DeserializeAsyncEnumerable<Payload>(input, options));
        else
            await Assert.ThrowsAsync<NotSupportedException>(() => S.DeserializeAsync<Payload>(input, options).AsTask());
        Assert.True(options.IsReadOnly);
        Assert.Equal(0, gates.Reads);
        Assert.False(input.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Private_async_cancellation_settles_pending_refill_without_closing_input(bool list)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream(list ? "<List><Item>7</Item></List>" : "<Int32>7</Int32>", gates);
        using var cancellation = new CancellationTokenSource();
        var options = new XmlSerializerOptions();
        var iterator = list ? S.DeserializeAsyncEnumerable<int>(input, options, cancellation.Token).GetAsyncEnumerator() : null;
        Task pending = iterator is null ? S.DeserializeAsync<int>(input, options, cancellation.Token).AsTask()
            : iterator.MoveNextAsync().AsTask();
        var release = await gates.Next();
        try
        {
            Assert.Equal(cancellation.Token, gates.LastToken);
            cancellation.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, gates.Active);
            Assert.False(input.Closed);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(P3RefillGates.Limit));
        if (iterator is not null) await iterator.DisposeAsync();
        Assert.Equal(0, gates.Active);
        Assert.True(options.IsReadOnly);
        Assert.False(input.Closed);
    }

    private static async Task Scalar<T>(string xml, T? expected)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream(xml, gates);
        var options = new XmlSerializerOptions();
        var operation = S.DeserializeAsync<T>(input, options).AsTask();
        await gates.Drive(operation);
        Assert.Equal(expected, await operation);
        Assert.True(gates.Eof);
        Assert.Equal(0, gates.Active);
        Assert.True(options.IsReadOnly);
        Assert.False(input.Closed);
    }

    private static async Task List<T>(string xml, T?[] expected)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream(xml, gates);
        var options = new XmlSerializerOptions();
        var source = S.DeserializeAsyncEnumerable<T>(input, options);
        Assert.Equal(0, gates.Reads); // Cold until the first pull.
        var iterator = source.GetAsyncEnumerator();
        Assert.Throws<InvalidOperationException>(() => source.GetAsyncEnumerator());
        var values = new List<T?>();
        async Task ReadAll()
        {
            await using (iterator)
                while (await iterator.MoveNextAsync()) values.Add(iterator.Current);
        }
        await gates.Drive(ReadAll());
        Assert.Equal(expected, values);
        Assert.True(gates.Eof);
        Assert.Equal(0, gates.Active);
        Assert.True(options.IsReadOnly);
        Assert.False(input.Closed);
    }

    [XmlRoot("route")]
    public sealed class Payload
    {
        public int Value { get; set; }
        public string Label { get; set; } = "";
    }

    private sealed class BorrowedReader(string value) : StringReader(value)
    {
        internal bool Closed;
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    private sealed class BorrowedWriter : StringWriter
    {
        internal bool Closed;
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}
