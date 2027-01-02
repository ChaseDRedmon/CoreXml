using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class Utf8XmlNamespaceResolverTests
{
    [Test]
    public void ScopePushDeclareShadowUndeclareAndPop_MatchesNamespacesInXml10()
    {
        using var ns = new Utf8XmlNamespaceResolver();
        ns.CurrentDepth.ShouldBe(0);
        ns.BindingCount.ShouldBe(0);
        ns.HasBindings.ShouldBeFalse();

        // Depth 1: default namespace + prefix p
        ns.PushScope();
        ns.CurrentDepth.ShouldBe(1);
        ns.TryDeclare(ReadOnlySpan<byte>.Empty, "xmlns"u8, "urn:default:1"u8).ShouldBeTrue();
        ns.TryDeclare("xmlns"u8, "p"u8, "urn:p:1"u8).ShouldBeTrue();
        ns.TryDeclare(ReadOnlySpan<byte>.Empty, "id"u8, "x1"u8).ShouldBeFalse();
        ns.BindingCount.ShouldBe(2);
        ns.HasBindings.ShouldBeTrue();

        // Unprefixed element inherits default namespace; unprefixed attribute is ALWAYS empty namespace
        Encoding.UTF8.GetString(ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false)).ShouldBe("urn:default:1");
        ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: true).IsEmpty.ShouldBeTrue();
        Encoding.UTF8.GetString(ns.LookupNamespace("p"u8, isAttribute: false)).ShouldBe("urn:p:1");
        Encoding.UTF8.GetString(ns.LookupNamespace("p"u8, isAttribute: true)).ShouldBe("urn:p:1");
        Encoding.UTF8.GetString(ns.LookupNamespace("xml"u8, isAttribute: true)).ShouldBe("http://www.w3.org/XML/1998/namespace");

        // Depth 2: undeclare default namespace (xmlns=""), shadow p -> urn:p:2
        ns.PushScope();
        ns.Declare(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);
        ns.Declare("p"u8, "urn:p:2"u8);
        ns.BindingCount.ShouldBe(4);
        ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false).IsEmpty.ShouldBeTrue();
        Encoding.UTF8.GetString(ns.LookupNamespace("p"u8)).ShouldBe("urn:p:2");

        // TryLookupPrefix skips shadowed urn:p:1 and finds urn:p:2 -> "p", empty -> ""
        ns.TryLookupPrefix("urn:p:1"u8, out _).ShouldBeFalse();
        ns.TryLookupPrefix("urn:p:2"u8, out ReadOnlySpan<byte> pfx2).ShouldBeTrue();
        pfx2.SequenceEqual("p"u8).ShouldBeTrue();
        ns.TryLookupPrefix(ReadOnlySpan<byte>.Empty, out ReadOnlySpan<byte> emptyPfx).ShouldBeTrue();
        emptyPfx.IsEmpty.ShouldBeTrue();
        ns.TryLookupPrefix(Utf8XmlNamespaceResolver.XmlNamespaceUtf8, out ReadOnlySpan<byte> xmlPfx).ShouldBeTrue();
        xmlPfx.SequenceEqual("xml"u8).ShouldBeTrue();

        // GetBinding inspection
        ns.GetBinding(1, out int bDepth, out ReadOnlySpan<byte> bPfx, out ReadOnlySpan<byte> bUri);
        bDepth.ShouldBe(1);
        bPfx.SequenceEqual("p"u8).ShouldBeTrue();
        bUri.SequenceEqual("urn:p:1"u8).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ns.GetBinding(-1, out _, out _, out _));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ns.GetBinding(4, out _, out _, out _));

        // Pop depth 2 -> depth 1 bindings restored
        ns.PopScope();
        ns.CurrentDepth.ShouldBe(1);
        ns.BindingCount.ShouldBe(2);
        Encoding.UTF8.GetString(ns.LookupNamespace(ReadOnlySpan<byte>.Empty)).ShouldBe("urn:default:1");
        Encoding.UTF8.GetString(ns.LookupNamespace("p"u8)).ShouldBe("urn:p:1");
        ns.TryLookupPrefix(ReadOnlySpan<byte>.Empty, out _).ShouldBeFalse();

        // Pop depth 1 -> empty
        ns.PopScope();
        ns.CurrentDepth.ShouldBe(0);
        ns.BindingCount.ShouldBe(0);
        ns.HasBindings.ShouldBeFalse();
    }

    [Test]
    public void ReservationAndIllegalBindings_RejectPerNamespacesInXml10()
    {
        using var ns = new Utf8XmlNamespaceResolver();

        // Depth 0 guards
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ns.PopScope());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ns.Declare("p"u8, "urn:x"u8));

        ns.PushScope();

        // Explicit legal xml binding is allowed
        ns.Declare("xml"u8, Utf8XmlNamespaceResolver.XmlNamespaceUtf8);

        // Illegal bindings
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("xmlns"u8, "urn:any"u8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("xmlns"u8, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("p"u8, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare(ReadOnlySpan<byte>.Empty, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("xml"u8, "urn:wrong"u8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("other"u8, Utf8XmlNamespaceResolver.XmlNamespaceUtf8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare(ReadOnlySpan<byte>.Empty, Utf8XmlNamespaceResolver.XmlNamespaceUtf8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.Declare("p"u8, ReadOnlySpan<byte>.Empty)); // XML 1.0 prefix undeclaration illegal

        // Undeclared / reserved prefix lookups fail closed
        ns.TryLookupNamespace("missing"u8, isAttribute: false, out _).ShouldBeFalse();
        ns.TryLookupNamespace("xmlns"u8, isAttribute: false, out _).ShouldBeFalse();
        ns.TryLookupNamespace("xmlns"u8, isAttribute: true, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.LookupNamespace("missing"u8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.LookupNamespace("xmlns"u8));
    }

    [Test]
    public void ExpandedAttributeUniqueness_DetectsDuplicatesInLinearAndWideHashPaths()
    {
        using var ns = new Utf8XmlNamespaceResolver();
        ns.PushScope();
        ns.Declare("a"u8, "urn:shared"u8);
        ns.Declare("b"u8, "urn:shared"u8);

        // Small element (linear path <= 32)
        ns.BeginAttributeCheck();
        ns.TryAddExpandedAttribute(ReadOnlySpan<byte>.Empty, "id"u8).ShouldBeTrue();
        ns.TryAddExpandedAttribute(ns.LookupNamespace("a"u8, isAttribute: true), "id"u8).ShouldBeTrue();
        ns.TryAddExpandedAttribute(ns.LookupNamespace("b"u8, isAttribute: true), "id"u8).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ns.AddExpandedAttribute(ns.LookupNamespace("b"u8, isAttribute: true), "id"u8));

        // Wide element (> 32 attributes -> open-addressed hash table path + resize > 64)
        ns.BeginAttributeCheck();
        for (int i = 0; i < 90; i++)
        {
            byte[] local = Encoding.UTF8.GetBytes($"attr{i}");
            ns.TryAddExpandedAttribute("urn:shared"u8, local).ShouldBeTrue();
        }

        // Duplicate of early, boundary, and late attributes detected in O(1)
        ns.TryAddExpandedAttribute("urn:shared"u8, "attr0"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:shared"u8, "attr32"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:shared"u8, "attr89"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:other"u8, "attr0"u8).ShouldBeTrue();

        // Subsequent BeginAttributeCheck clears hash state cleanly
        ns.BeginAttributeCheck();
        ns.TryAddExpandedAttribute("urn:shared"u8, "attr0"u8).ShouldBeTrue();
    }

    [Test]
    public void MaxBindings_ResetZeroAllocReuse_And_DisposeSafety()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlNamespaceResolver(-1));

        using (var zero = new Utf8XmlNamespaceResolver(maxBindings: 0))
        {
            zero.PushScope();
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => zero.Declare("p"u8, "urn:x"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        var resolver = new Utf8XmlNamespaceResolver(maxBindings: 4);
        resolver.MaxBindings.ShouldBe(4);

        // Warmup so pooled buffers are rented and Tier-1/Dynamic PGO JIT stabilizes, then verify a full
        // 200-cycle steady-state pass allocates 0 bytes (retrying up to 5 windows in case background PGO
        // tier-up fires mid-window; any real per-cycle allocation fails every window).
        long allocated = -1;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            for (int i = 0; i < 64; i++)
                RunDocumentCycle(resolver);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
                RunDocumentCycle(resolver);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0L)
                break;
        }
        allocated.ShouldBe(0L);

        // Dispose is idempotent and subsequent operations throw ObjectDisposedException
        resolver.Dispose();
        resolver.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.PushScope());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.Reset());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.TryDeclare(ReadOnlySpan<byte>.Empty, "id"u8, "v"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => resolver.TryLookupNamespace("p"u8, isAttribute: false, out _));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = resolver.BindingCount);

        static void RunDocumentCycle(Utf8XmlNamespaceResolver r)
        {
            r.Reset();
            r.PushScope();
            r.Declare(ReadOnlySpan<byte>.Empty, "urn:root"u8);
            r.Declare("ns"u8, "urn:child"u8);
            r.BeginAttributeCheck();
            r.AddExpandedAttribute(ReadOnlySpan<byte>.Empty, "id"u8);
            r.AddExpandedAttribute(r.LookupNamespace("ns"u8, isAttribute: true), "id"u8);
            for (int j = 0; j < 20; j++)
            {
                r.PushScope();
                r.Declare("tmp"u8, "urn:temp:namespace:uri"u8);
                _ = r.LookupNamespace("tmp"u8);
                _ = r.LookupNamespace("ns"u8);
                r.PopScope();
            }
            r.PopScope();
        }
    }

    [Test]
    public void CharSpanOverloads_StackAndPoolPaths_AndZeroSteadyStateAllocations()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        resolver.PushScope();

        // Short stackalloc path: Declare, TryDeclare, TryLookupNamespace (byte span & string), LookupNamespace, TryAddExpandedAttribute
        resolver.Declare(ReadOnlySpan<char>.Empty, "urn:default".AsSpan());
        resolver.Declare("p"u8, "urn:prefix-utf8".AsSpan());
        resolver.TryDeclare("xmlns".AsSpan(), "s".AsSpan(), "urn:soap".AsSpan()).ShouldBeTrue();
        resolver.TryDeclare("s".AsSpan(), "attr".AsSpan(), "val".AsSpan()).ShouldBeFalse();

        resolver.TryLookupNamespace(ReadOnlySpan<char>.Empty, isAttribute: false, out string? defNs).ShouldBeTrue();
        defNs.ShouldBe("urn:default");
        resolver.TryLookupNamespace(ReadOnlySpan<char>.Empty, isAttribute: true, out string? attrDefNs).ShouldBeTrue();
        attrDefNs.ShouldBe(string.Empty);
        resolver.LookupNamespace("p".AsSpan()).ShouldBe("urn:prefix-utf8");
        resolver.TryLookupNamespace("s".AsSpan(), isAttribute: true, out ReadOnlySpan<byte> soapUtf8).ShouldBeTrue();
        soapUtf8.SequenceEqual("urn:soap"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("missing".AsSpan(), isAttribute: false, out string? missing).ShouldBeFalse();
        missing.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => resolver.LookupNamespace("missing".AsSpan()));

        // Duplicate expanded attribute check via char spans
        resolver.BeginAttributeCheck();
        resolver.TryAddExpandedAttribute("urn:soap".AsSpan(), "id".AsSpan()).ShouldBeTrue();
        resolver.TryAddExpandedAttribute("urn:soap".AsSpan(), "id".AsSpan()).ShouldBeFalse();
        resolver.TryAddExpandedAttribute(ReadOnlySpan<char>.Empty, "id".AsSpan()).ShouldBeTrue();

        // Long (> 256 byte) prefix & URI exercise ArrayPool fallback cleanly
        string longPrefix = "p" + new string('a', 120);
        string longUri = "urn:long:" + new string('u', 400);
        resolver.Declare(longPrefix.AsSpan(), longUri.AsSpan());
        resolver.LookupNamespace(longPrefix.AsSpan()).ShouldBe(longUri);
        resolver.TryAddExpandedAttribute(longUri.AsSpan(), longPrefix.AsSpan()).ShouldBeTrue();
        resolver.TryAddExpandedAttribute(longUri.AsSpan(), longPrefix.AsSpan()).ShouldBeFalse();

        resolver.PopScope();

        // Warmup + steady-state zero-allocation check for ReadOnlySpan<char> Declare/TryLookupNamespace(out ReadOnlySpan<byte>)/TryAddExpandedAttribute
        for (int i = 0; i < 40; i++)
            RunCharCycle(resolver);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            RunCharCycle(resolver);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        allocated.ShouldBe(0L);

        static void RunCharCycle(Utf8XmlNamespaceResolver r)
        {
            r.Reset();
            r.PushScope();
            r.Declare("ns".AsSpan(), "urn:zero-alloc".AsSpan());
            r.TryLookupNamespace("ns".AsSpan(), isAttribute: false, out ReadOnlySpan<byte> uri).ShouldBeTrue();
            uri.SequenceEqual("urn:zero-alloc"u8).ShouldBeTrue();
            r.BeginAttributeCheck();
            r.TryAddExpandedAttribute("urn:zero-alloc".AsSpan(), "id".AsSpan()).ShouldBeTrue();
            r.PopScope();
        }
    }

    [Test]
    public void TryAddExpandedAttribute_LinearToHashedTransitionAndResetCleanup()
    {
        using var ns = new Utf8XmlNamespaceResolver();
        ns.PushScope();

        // Linear-only boundary (count 1..32) detects duplicates without spilling to hash table
        ns.BeginAttributeCheck();
        for (int i = 0; i < 32; i++)
        {
            byte[] local = Encoding.UTF8.GetBytes($"a{i}");
            ns.TryAddExpandedAttribute("urn:same"u8, local).ShouldBeTrue();
            // Duplicate check against entry 0 and most recent entry while strictly linear
            ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeFalse();
            ns.TryAddExpandedAttribute("urn:same"u8, local).ShouldBeFalse();
        }
        // Duplicate at exact boundary count == 32 (still linear)
        ns.TryAddExpandedAttribute("urn:same"u8, "a15"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a31"u8).ShouldBeFalse();

        // 33rd unique attribute triggers BuildAttributeBuckets(..., computeHashes: true) hash backfill
        ns.TryAddExpandedAttribute("urn:same"u8, "a32"u8).ShouldBeTrue();

        // Immediately after spill (count == 33), duplicates of early/mid/boundary/new entries must fail
        ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a15"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a31"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a32"u8).ShouldBeFalse();
        // Same local name with distinct namespace URI is distinct
        ns.TryAddExpandedAttribute("urn:other"u8, "a0"u8).ShouldBeTrue();

        // Cross resize threshold (> 64 entries) and verify existing hashes survive resize
        for (int i = 33; i < 100; i++)
            ns.TryAddExpandedAttribute("urn:same"u8, Encoding.UTF8.GetBytes($"a{i}")).ShouldBeTrue();

        ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a32"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a64"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a99"u8).ShouldBeFalse();

        // BeginAttributeCheck cleans spilled buckets so alternating linear & spilled tags stay clean
        ns.BeginAttributeCheck();
        ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeTrue();
        ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeFalse();

        // Reset after a spilled tag cleans all buckets cleanly
        for (int i = 1; i < 40; i++)
            ns.TryAddExpandedAttribute("urn:same"u8, Encoding.UTF8.GetBytes($"a{i}")).ShouldBeTrue();
        ns.Reset();
        ns.PushScope();
        ns.BeginAttributeCheck();
        for (int i = 0; i < 40; i++)
            ns.TryAddExpandedAttribute("urn:same"u8, Encoding.UTF8.GetBytes($"a{i}")).ShouldBeTrue();
        ns.TryAddExpandedAttribute("urn:same"u8, "a0"u8).ShouldBeFalse();
        ns.TryAddExpandedAttribute("urn:same"u8, "a39"u8).ShouldBeFalse();
    }
}
