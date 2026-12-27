using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class P4GeneratedReadOrderingTests
{
    internal static readonly List<string> Events = [];
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,true)]
    public void Byte_span_keeps_nested_constructor_and_encounter_order_once(Xml10Edition edition, bool generated)
    {
        byte[] wire = Encoding.UTF8.GetBytes("<P4ReadRoot><Child><B>2</B><A>1</A></Child><Last>3</Last><First>4</First></P4ReadRoot>");
        var options = new XmlSerializerOptions { XmlEdition = edition };
        Events.Clear();
        var value = generated
            ? S.Deserialize<P4ReadRoot>(wire.AsSpan(), new P4ReadOrderingContext(options))
            : S.Deserialize<P4ReadRoot>(wire.AsSpan(), options);
        value.ShouldNotBeNull();
        value.Child.ShouldNotBeNull();
        ((value.Child.A, value.Child.B, value.Last, value.First, value.Omitted)).ShouldBe((1, 2, 3, 4, 5));
        NUnit.Framework.Assert.That(Events, Is.EqualTo(new[] { "root", "child", "B", "A", "Child", "Last", "First" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,true)]
    public void Short_borrowed_stream_keeps_nested_constructor_and_encounter_order_once(Xml10Edition edition, bool generated)
    {
        byte[] wire = Encoding.UTF8.GetBytes("<P4ReadRoot><Child><B>2</B><A>1</A></Child><Last>3</Last><First>4</First></P4ReadRoot>");
        using var stream = new ShortInput(wire);
        var options = new XmlSerializerOptions { XmlEdition = edition };
        Events.Clear();
        var value = generated
            ? S.Deserialize<P4ReadRoot>(stream, new P4ReadOrderingContext(options))
            : S.Deserialize<P4ReadRoot>(stream, options);
        value.ShouldNotBeNull();
        value.Child.ShouldNotBeNull();
        ((value.Child.A, value.Child.B, value.Last, value.First, value.Omitted)).ShouldBe((1, 2, 3, 4, 5));
        NUnit.Framework.Assert.That(Events, Is.EqualTo(new[] { "root", "child", "B", "A", "Child", "Last", "First" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        (stream.ReadCalls > 1).ShouldBeTrue();
        stream.CanRead.ShouldBeTrue();
    }

    private sealed class ShortInput(byte[] wire) : MemoryStream(wire, writable: false)
    {
        internal int ReadCalls { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            return base.Read(buffer, offset, Math.Min(count, 3));
        }
        public override int Read(Span<byte> buffer)
        {
            ReadCalls++;
            return base.Read(buffer[..Math.Min(buffer.Length, 3)]);
        }
    }
}

public sealed class P4ReadRoot
{
    private P4ReadChild? _child;
    private int _first, _last, _omitted = 5;
    public P4ReadRoot() => P4GeneratedReadOrderingTests.Events.Add("root");
    public int First { get => _first; set { _first = value; P4GeneratedReadOrderingTests.Events.Add("First"); } }
    public P4ReadChild? Child { get => _child; set { _child = value; P4GeneratedReadOrderingTests.Events.Add("Child"); } }
    public int Last { get => _last; set { _last = value; P4GeneratedReadOrderingTests.Events.Add("Last"); } }
    public int Omitted { get => _omitted; set { _omitted = value; P4GeneratedReadOrderingTests.Events.Add("Omitted"); } }
}

public sealed class P4ReadChild
{
    private int _a, _b;
    public P4ReadChild() => P4GeneratedReadOrderingTests.Events.Add("child");
    public int A { get => _a; set { _a = value; P4GeneratedReadOrderingTests.Events.Add("A"); } }
    public int B { get => _b; set { _b = value; P4GeneratedReadOrderingTests.Events.Add("B"); } }
}

[XmlSerializable(typeof(P4ReadRoot))]
public partial class P4ReadOrderingContext : XmlSerializerContext;
