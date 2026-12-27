using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3PrivateSerializerRouteTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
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
            if (route % 2 == 0) stream.ToArray().ShouldBe(Encoding.UTF8.GetBytes(wire));
            else output.ToString().ShouldBe(wire);
        }
        else
        {
            var read = result.ShouldBeOfType<Payload>();
            read.Value.ShouldBe(17);
            read.Label.ShouldBe("é<&😀");
            if (route % 2 == 0) stream.Position.ShouldBe(stream.Length);
            else text.Peek().ShouldBe(-1);
        }
        options.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.WriteIndented = true);
        stream.CanRead.ShouldBeTrue();
        text.Closed.ShouldBeFalse();
        output.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Private_async_scalar_routes_use_real_awaited_reads_and_literal_values()
    {
        await Scalar("<?xml version='1.0'?><Int32>-17</Int32><!--tail-->", -17);
        await Scalar("<Boolean>true</Boolean>", true);
        await Scalar("<String>é&amp;<![CDATA[<😀>]]></String>", "é&<😀>");
        await Scalar<string>("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", null);
    }

    [Test]
    public async Task Private_async_lists_keep_scalar_nil_empty_and_single_use_contracts()
    {
        await List<int?>("<List><Item>1</Item><Item xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/><Item>-3</Item></List><!--tail-->", [1, null, -3]);
        await List("<List><Item>true</Item><Item>false</Item></List>", new[] { true, false });
        await List<string>("<List><Item>a&amp;b</Item><Item></Item><Item xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></List>", ["a&b", "", null]);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Private_async_admission_rejects_unsupported_contract_before_transport(bool list)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream("<route/>", gates);
        // P18.5 (6522cfad) enabled complex item types on DeserializeAsyncEnumerable<T>;
        // DTD-enabled options remain synchronously rejected before any transport read.
        var options = new XmlSerializerOptions { AllowDtd = true };
        if (list)
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.DeserializeAsyncEnumerable<Payload>(input, options));
        else
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => S.DeserializeAsync<Payload>(input, options).AsTask());
        options.IsReadOnly.ShouldBeTrue();
        gates.Reads.ShouldBe(0);
        input.Closed.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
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
            gates.LastToken.ShouldBe(cancellation.Token);
            cancellation.Cancel();
            pending.IsCompleted.ShouldBeFalse();
            gates.Active.ShouldBe(1);
            input.Closed.ShouldBeFalse();
        }
        finally { release.TrySetResult(); }
        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(P3RefillGates.Limit));
        if (iterator is not null) await iterator.DisposeAsync();
        gates.Active.ShouldBe(0);
        options.IsReadOnly.ShouldBeTrue();
        input.Closed.ShouldBeFalse();
    }

    private static async Task Scalar<T>(string xml, T? expected)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream(xml, gates);
        var options = new XmlSerializerOptions();
        var operation = S.DeserializeAsync<T>(input, options).AsTask();
        await gates.Drive(operation);
        (await operation).ShouldBe(expected);
        gates.Eof.ShouldBeTrue();
        gates.Active.ShouldBe(0);
        options.IsReadOnly.ShouldBeTrue();
        input.Closed.ShouldBeFalse();
    }

    private static async Task List<T>(string xml, T?[] expected)
    {
        var gates = new P3RefillGates();
        using var input = new P3AwaitedStream(xml, gates);
        var options = new XmlSerializerOptions();
        var source = S.DeserializeAsyncEnumerable<T>(input, options);
        gates.Reads.ShouldBe(0); // Cold until the first pull.
        var iterator = source.GetAsyncEnumerator();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => source.GetAsyncEnumerator());
        var values = new List<T?>();
        async Task ReadAll()
        {
            await using (iterator)
                while (await iterator.MoveNextAsync()) values.Add(iterator.Current);
        }
        await gates.Drive(ReadAll());
        values.ShouldBe(expected);
        gates.Eof.ShouldBeTrue();
        gates.Active.ShouldBe(0);
        options.IsReadOnly.ShouldBeTrue();
        input.Closed.ShouldBeFalse();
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
