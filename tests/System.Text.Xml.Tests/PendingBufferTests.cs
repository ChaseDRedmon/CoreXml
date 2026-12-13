using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class PendingBufferTests
{
    private readonly record struct Entry(int Id, object? Value);

    [Fact]
    public void Growing_and_returning_one_list_does_not_change_other_live_lists()
    {
        var buffers = new PendingBuffer<Entry>[192];
        try
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                buffers[i].AddSlot() = new(i, "one");
                buffers[i].AddSlot() = new(-i, "two");
            }
            for (int i = buffers.Length - 1; i >= 0; i -= 2)
            {
                for (int j = 2; j < 70; j++)
                    buffers[i].AddSlot() = new(j, "grown");
                Assert.Equal(new Entry(i, "one"), buffers[i].Span[0]);
                Assert.Equal(new Entry(-i, "two"), buffers[i].Span[1]);
                Assert.Equal(new Entry(69, "grown"), buffers[i].Span[^1]);
                buffers[i].Dispose();
                Assert.True(buffers[i].MutableSpan.IsEmpty);
            }

            for (int i = 0; i < buffers.Length; i += 2)
            {
                Assert.Equal(2, buffers[i].Count);
                Assert.Equal(new Entry(i, "one"), buffers[i].Span[0]);
                Assert.Equal(new Entry(-i, "two"), buffers[i].Span[1]);
                buffers[i].MutableSpan[0] = new(123, "changed");
                Assert.Equal(new Entry(123, "changed"), buffers[i].Span[0]);
            }
        }
        finally
        {
            for (int i = 0; i < buffers.Length; i++) buffers[i].Dispose();
        }
    }

    [Fact]
    public void A_detached_list_keeps_its_rental_when_the_next_list_starts()
    {
        var first = new PendingBuffer<Entry>();
        try
        {
            for (int i = 0; i < 8; i++) first.AddSlot() = new(i, "first");
            for (int j = 0; j < 40; j++)
            {
                var next = new PendingBuffer<Entry>();
                try
                {
                    for (int i = 0; i < 32; i++) next.AddSlot() = new(i, "next");
                    Assert.Equal(new Entry(7, "next"), next.Span[7]);
                    Assert.Equal(new Entry(7, "first"), first.Span[7]);
                }
                finally { next.Dispose(); }
            }
        }
        finally { first.Dispose(); }
    }

    [Fact]
    public void A_disposed_slice_releases_references_even_while_a_sibling_remains_active()
    {
        var weak = ReleaseNeighbor(out var keeper);
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(weak.IsAlive);
            Assert.Equal(new Entry(42, "kept"), keeper.Span[0]);
        }
        finally { keeper.Dispose(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ReleaseNeighbor(out PendingBuffer<Entry> keeper)
    {
        keeper = new();
        keeper.AddSlot() = new(42, "kept");
        var other = new PendingBuffer<Entry>();
        var value = new object();
        other.AddSlot() = new(0, value);
        other.Dispose();
        return new WeakReference(value);
    }

    [Fact]
    public async Task Distinct_leases_can_be_returned_on_other_threads()
    {
        var slots = new PendingBuffer<Entry>[4096];
        for (int i = 0; i < slots.Length; i++) slots[i].AddSlot() = new(i, "value");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(lane => Task.Run(() =>
        {
            for (int i = lane; i < slots.Length; i += 4)
            {
                Assert.Equal(new Entry(i, "value"), slots[i].Span[0]);
                slots[i].Dispose();
                slots[i].AddSlot() = new(~i, "reused");
            }
        })));
        for (int i = 0; i < slots.Length; i++)
        {
            Assert.Equal(new Entry(~i, "reused"), slots[i].Span[0]);
            slots[i].Dispose();
        }
    }

    [Fact]
    public void Generated_read_validates_before_construction_and_is_reentrant()
    {
        var ctx = PendingGraphContext.Default;
        var graph = new PendingGraph
        {
            Orders = Enumerable.Range(0, 100).Select(i => new BufOrder
            {
                Id = i,
                Items = Enumerable.Range(0, (i % 5) + 1).Select(j => new BufItem { Name = "item", Sku = i * 10 + j }).ToList(),
            }).ToList(),
        };
        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(graph, ctx);
        int calls = 0;
        PendingGraph.Created = () =>
        {
            calls++;
            PendingGraph.Created = null;
            Assert.True(ctx.TryDeserialize(typeof(PendingGraph), wire, out var inner));
            Verify(Assert.IsType<PendingGraph>(inner));
        };
        try
        {
            Assert.False(ctx.TryDeserialize(typeof(PendingGraph), wire.AsSpan(0, wire.Length - 1), out _));
            Assert.Equal(0, calls);
            Assert.True(ctx.TryDeserialize(typeof(PendingGraph), wire, out var outer));
            Assert.Equal(1, calls);
            Verify(Assert.IsType<PendingGraph>(outer));
        }
        finally { PendingGraph.Created = null; }

        static void Verify(PendingGraph read)
        {
            Assert.Equal(100, read.Orders.Count);
            for (int i = 0; i < read.Orders.Count; i++)
            {
                Assert.Equal(i, read.Orders[i].Id);
                var items = read.Orders[i].Items;
                Assert.Equal((i % 5) + 1, items.Count);
                for (int j = 0; j < items.Count; j++)
                {
                    Assert.Equal(i * 10 + j, items[j].Sku);
                    Assert.Equal("item", items[j].Name);
                }
            }
        }
    }
}

public sealed class PendingGraph
{
    internal static Action? Created { get; set; }
    public PendingGraph() => Created?.Invoke();
    public List<BufOrder> Orders { get; set; } = [];
}

[XmlSerializable(typeof(PendingGraph))]
public partial class PendingGraphContext : XmlSerializerContext;
