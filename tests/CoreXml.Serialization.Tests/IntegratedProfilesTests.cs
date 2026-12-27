using System.Collections.Concurrent;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class IntegratedProfilesTests
{
    [Test]
    public void Scalar_and_collection_profiles_share_metadata_and_generic_context_char_span_routes()
    {
        const string xml = """
            <IntegratedProfileModel>
              <Set><Item>1</Item><Item>01</Item><Item>2</Item></Set>
              <Queue><Item>1.0004882812500000001</Item><Item>2</Item></Queue>
              <Stack><Item>1</Item><Item>2</Item><Item>3</Item></Stack>
              <ConcurrentQueue><Item>AQI=</Item><Item>BAU=</Item></ConcurrentQueue>
              <ConcurrentStack><Item>AQI=</Item><Item>BAU=</Item></ConcurrentStack>
              <Dictionary><Entry key="v"><Value>1.2.3.4</Value></Entry></Dictionary>
              <Nested><Item><Item><N>17</N></Item><Item><N>17</N></Item><Item><N>23</N></Item></Item></Nested>
            </IntegratedProfileModel>
            """;
        var context = new IntegratedProfile();
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(IntegratedProfileModel))!;
        var manual = new XmlTypeInfo(typeof(IntegratedProfileModel), "IntegratedProfileModel",
            static () => new IntegratedProfileModel(), reflection.Properties);
        context.GetTypeInfo(typeof(IntegratedProfileLeaf)).ShouldNotBeNull();
        var values = new List<IntegratedProfileModel>();
        foreach (var info in new[] { reflection, manual, context.IntegratedProfileModel })
            values.Add(Serializer.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<IntegratedProfileModel>());
        values.Add(Serializer.Deserialize<IntegratedProfileModel>(xml.AsSpan(), context)!);

        foreach (var value in values)
        {
            value.Set.Count.ShouldBe(2);
            value.Set.SetEquals(new Int128[] { 1, 2 }).ShouldBeTrue();
            value.Queue.Select(BitConverter.HalfToUInt16Bits).ShouldBe(new ushort[] { 0x3c01, 0x4000 });
            value.Stack.ToArray().ShouldBe(new UInt128[] { 3, 2, 1 });
            var queue = value.ConcurrentQueue.ToArray();
            queue.Length.ShouldBe(2);
            queue[0].ToArray().ShouldBe(new byte[] { 1, 2 });
            queue[1].ToArray().ShouldBe(new byte[] { 4, 5 });
            var stack = value.ConcurrentStack.ToArray();
            stack.Length.ShouldBe(2);
            stack[0].ToArray().ShouldBe(new byte[] { 4, 5 });
            stack[1].ToArray().ShouldBe(new byte[] { 1, 2 });
            value.Dictionary.ShouldHaveSingleItem().Value.ShouldBe(new Version(1, 2, 3, 4));
            value.Dictionary.ContainsKey("v").ShouldBeTrue();
            value.Nested.ShouldHaveSingleItem().Select(leaf => leaf.N).ShouldBe(new[] { 17, 17, 23 });

            var wire = XElement.Parse(Serializer.Serialize(value, context));
            wire.Name.LocalName.ShouldBe("IntegratedProfileModel");
            var setItems = wire.Element("Set")!.Elements("Item").Select(item => item.Value).ToArray();
            setItems.Length.ShouldBe(2);
            new HashSet<string>(setItems, StringComparer.Ordinal).SetEquals(new[] { "1", "2" }).ShouldBeTrue();
            wire.Element("Queue")!.Elements("Item").Count().ShouldBe(2);
            NUnit.Framework.Assert.That(wire.Element("Stack")!.Elements("Item").Select(item => item.Value), Is.EqualTo(new[] { "3", "2", "1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(wire.Element("ConcurrentQueue")!.Elements("Item").Select(item => item.Value), Is.EqualTo(new[] { "AQI=", "BAU=" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            // Stack enumeration is top-first; reading this wire intentionally reverses it again.
            NUnit.Framework.Assert.That(wire.Element("ConcurrentStack")!.Elements("Item").Select(item => item.Value), Is.EqualTo(new[] { "BAU=", "AQI=" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var entry = wire.Element("Dictionary")!.Elements("Entry").ShouldHaveSingleItem();
            ((string?)entry.Attribute("key")).ShouldBe("v");
            entry.Element("Value")!.Value.ShouldBe("1.2.3.4");
            NUnit.Framework.Assert.That(wire.Element("Nested")!.Elements("Item").ShouldHaveSingleItem()
                .Elements("Item").Select(item => item.Element("N")!.Value), Is.EqualTo(new[] { "17", "17", "23" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }
}

public sealed class IntegratedProfileModel
{
    public ISet<Int128> Set { get; set; } = new HashSet<Int128>();
    public Queue<Half> Queue { get; set; } = new();
    public Stack<UInt128> Stack { get; set; } = new();
    public ConcurrentQueue<Memory<byte>> ConcurrentQueue { get; set; } = new();
    public ConcurrentStack<ReadOnlyMemory<byte>> ConcurrentStack { get; set; } = new();
    public IReadOnlyDictionary<string, Version> Dictionary { get; set; } = new Dictionary<string, Version>(StringComparer.Ordinal);
    public List<Queue<IntegratedProfileLeaf>> Nested { get; set; } = new();
}

public sealed class IntegratedProfileLeaf { public int N { get; set; } }

[XmlSerializable(typeof(IntegratedProfileModel))]
public partial class IntegratedProfile : XmlSerializerContext { }
