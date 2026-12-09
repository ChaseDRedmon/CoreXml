using System.Collections.Concurrent;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IntegratedProfilesTests
{
    [Fact]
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
        Assert.NotNull(context.GetTypeInfo(typeof(IntegratedProfileLeaf)));
        var values = new List<IntegratedProfileModel>();
        foreach (var info in new[] { reflection, manual, context.IntegratedProfileModel })
            values.Add(Assert.IsType<IntegratedProfileModel>(Serializer.Deserialize(xml, new XmlSerializerOptions(), info)));
        values.Add(Serializer.Deserialize<IntegratedProfileModel>(xml.AsSpan(), context)!);

        foreach (var value in values)
        {
            Assert.Equal(2, value.Set.Count);
            Assert.True(value.Set.SetEquals(new Int128[] { 1, 2 }));
            Assert.Equal(new ushort[] { 0x3c01, 0x4000 }, value.Queue.Select(BitConverter.HalfToUInt16Bits));
            Assert.Equal(new UInt128[] { 3, 2, 1 }, value.Stack.ToArray());
            var queue = value.ConcurrentQueue.ToArray();
            Assert.Equal(2, queue.Length);
            Assert.Equal(new byte[] { 1, 2 }, queue[0].ToArray());
            Assert.Equal(new byte[] { 4, 5 }, queue[1].ToArray());
            var stack = value.ConcurrentStack.ToArray();
            Assert.Equal(2, stack.Length);
            Assert.Equal(new byte[] { 4, 5 }, stack[0].ToArray());
            Assert.Equal(new byte[] { 1, 2 }, stack[1].ToArray());
            Assert.Equal(new Version(1, 2, 3, 4), Assert.Single(value.Dictionary).Value);
            Assert.True(value.Dictionary.ContainsKey("v"));
            Assert.Equal(new[] { 17, 17, 23 }, Assert.Single(value.Nested).Select(leaf => leaf.N));

            var wire = XElement.Parse(Serializer.Serialize(value, context));
            Assert.Equal("IntegratedProfileModel", wire.Name.LocalName);
            var setItems = wire.Element("Set")!.Elements("Item").Select(item => item.Value).ToArray();
            Assert.Equal(2, setItems.Length);
            Assert.True(new HashSet<string>(setItems, StringComparer.Ordinal).SetEquals(new[] { "1", "2" }));
            Assert.Equal(2, wire.Element("Queue")!.Elements("Item").Count());
            Assert.Equal(new[] { "3", "2", "1" }, wire.Element("Stack")!.Elements("Item").Select(item => item.Value), StringComparer.Ordinal);
            Assert.Equal(new[] { "AQI=", "BAU=" }, wire.Element("ConcurrentQueue")!.Elements("Item").Select(item => item.Value), StringComparer.Ordinal);
            // Stack enumeration is top-first; reading this wire intentionally reverses it again.
            Assert.Equal(new[] { "BAU=", "AQI=" }, wire.Element("ConcurrentStack")!.Elements("Item").Select(item => item.Value), StringComparer.Ordinal);
            var entry = Assert.Single(wire.Element("Dictionary")!.Elements("Entry"));
            Assert.Equal("v", (string?)entry.Attribute("key"));
            Assert.Equal("1.2.3.4", entry.Element("Value")!.Value);
            Assert.Equal(new[] { "17", "17", "23" }, Assert.Single(wire.Element("Nested")!.Elements("Item"))
                .Elements("Item").Select(item => item.Element("N")!.Value), StringComparer.Ordinal);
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
