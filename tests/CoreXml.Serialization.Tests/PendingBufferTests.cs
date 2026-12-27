using System.Runtime.CompilerServices;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PendingBufferTests
{
    private readonly record struct Entry(int Id, object? Value);

    [Test]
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
                buffers[i].Span[0].ShouldBe(new Entry(i, "one"));
                buffers[i].Span[1].ShouldBe(new Entry(-i, "two"));
                buffers[i].Span[^1].ShouldBe(new Entry(69, "grown"));
                buffers[i].Dispose();
                buffers[i].MutableSpan.IsEmpty.ShouldBeTrue();
            }

            for (int i = 0; i < buffers.Length; i += 2)
            {
                buffers[i].Count.ShouldBe(2);
                buffers[i].Span[0].ShouldBe(new Entry(i, "one"));
                buffers[i].Span[1].ShouldBe(new Entry(-i, "two"));
                buffers[i].MutableSpan[0] = new(123, "changed");
                buffers[i].Span[0].ShouldBe(new Entry(123, "changed"));
            }
        }
        finally
        {
            for (int i = 0; i < buffers.Length; i++) buffers[i].Dispose();
        }
    }

    [Test]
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
                    next.Span[7].ShouldBe(new Entry(7, "next"));
                    first.Span[7].ShouldBe(new Entry(7, "first"));
                }
                finally { next.Dispose(); }
            }
        }
        finally { first.Dispose(); }
    }

    [Test]
    public void A_disposed_slice_releases_references_even_while_a_sibling_remains_active()
    {
        var weak = ReleaseNeighbor(out var keeper);
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            weak.IsAlive.ShouldBeFalse();
            keeper.Span[0].ShouldBe(new Entry(42, "kept"));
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

    [Test]
    public async Task Distinct_leases_can_be_returned_on_other_threads()
    {
        var slots = new PendingBuffer<Entry>[4096];
        for (int i = 0; i < slots.Length; i++) slots[i].AddSlot() = new(i, "value");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(lane => Task.Run(() =>
        {
            for (int i = lane; i < slots.Length; i += 4)
            {
                slots[i].Span[0].ShouldBe(new Entry(i, "value"));
                slots[i].Dispose();
                slots[i].AddSlot() = new(~i, "reused");
            }
        })));
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i].Span[0].ShouldBe(new Entry(~i, "reused"));
            slots[i].Dispose();
        }
    }

    [Test]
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
            (ctx.TryDeserialize(typeof(PendingGraph), wire, out var inner)).ShouldBeTrue();
            Verify(inner.ShouldBeOfType<PendingGraph>());
        };
        try
        {
            (ctx.TryDeserialize(typeof(PendingGraph), wire.AsSpan(0, wire.Length - 1), out _)).ShouldBeFalse();
            calls.ShouldBe(0);
            (ctx.TryDeserialize(typeof(PendingGraph), wire, out var outer)).ShouldBeTrue();
            calls.ShouldBe(1);
            Verify(outer.ShouldBeOfType<PendingGraph>());
        }
        finally { PendingGraph.Created = null; }

        static void Verify(PendingGraph read)
        {
            read.Orders.Count.ShouldBe(100);
            for (int i = 0; i < read.Orders.Count; i++)
            {
                read.Orders[i].Id.ShouldBe(i);
                var items = read.Orders[i].Items;
                items.Count.ShouldBe((i % 5) + 1);
                for (int j = 0; j < items.Count; j++)
                {
                    items[j].Sku.ShouldBe(i * 10 + j);
                    items[j].Name.ShouldBe("item");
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
